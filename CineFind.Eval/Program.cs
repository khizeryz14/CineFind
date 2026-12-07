using System.Text.Json;
using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using OllamaSharp;
using Pgvector;
using Pgvector.EntityFrameworkCore;

var cfg = new ConfigurationBuilder()
    .AddUserSecrets<Program>()
    .AddEnvironmentVariables()
    .Build();

var aiOptions = cfg.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();

var dbOptions = new DbContextOptionsBuilder<CineFindDbContext>()
    .UseNpgsql(cfg.GetConnectionString("Default"), n => n.UseVector())
    .Options;

await using var db = new CineFindDbContext(dbOptions);

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(
        new Uri(aiOptions.OllamaUrl),
        aiOptions.EmbeddingModel);

Console.WriteLine($"Embedding model: {aiOptions.EmbeddingModel}");
Console.WriteLine($"Ollama URL: {aiOptions.OllamaUrl}");
Console.WriteLine($"Query prefix: {aiOptions.QueryPrefix}");

var goldenPath = args.FirstOrDefault() ?? "eval/golden.json";
var golden = JsonSerializer.Deserialize<List<GoldenItem>>(
    File.ReadAllText(goldenPath),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

// Vote-count rank of every film, used both to validate labels and to bucket by fame.
var allFilms = await db.Films.AsNoTracking()
    .OrderByDescending(f => f.VoteCount)
    .Select(f => new { f.Title, f.Year })
    .ToListAsync();

var voteRank = new Dictionary<string, int>();
int pos = 0;

foreach (var f in allFilms)
    voteRank.TryAdd($"{f.Title} ({f.Year})", ++pos);

// Validate labels against the database (before any split filtering).
var unknown = golden.Where(g => !voteRank.ContainsKey(g.Expected)).ToList();

foreach (var u in unknown)
    Console.WriteLine($"LABEL NOT IN DB: {u.Expected} (query: \"{u.Query}\")");

if (unknown.Count > 0)
{
    Console.WriteLine($"\n{unknown.Count} golden item(s) have labels missing from the database. Fix them and re-run.");
    Environment.ExitCode = 1;
    return;
}

// Optional split filter: Eval__Split=tune or Eval__Split=test (anything untagged counts as "tune").
var splitFilter = cfg["Eval:Split"];

if (!string.IsNullOrWhiteSpace(splitFilter))
    golden = golden
        .Where(g => string.Equals(g.Split ?? "tune", splitFilter, StringComparison.OrdinalIgnoreCase))
        .ToList();

Console.WriteLine($"Golden dataset: {golden.Count} queries" +
                  (string.IsNullOrWhiteSpace(splitFilter) ? "" : $" (split: {splitFilter})"));

SearchMode[] modes = [SearchMode.FilmOnly, SearchMode.ChunksOnly, SearchMode.Combined];
double[] weights = [0.00, 0.02, 0.04, 0.08];
const int K = 50;

var recallRuns = new List<(SearchMode Mode, double W, int Found)>();

foreach (var mode in modes)
foreach (double weight in weights)
{
    Console.WriteLine($"\n========== MODE: {mode} | W: {weight:F2} ==========");

    IFilmSearchService search = new FilmSearchService(
        db,
        embedder,
        Options.Create(new SearchOptions
        {
            PopularityWeight = weight,
            Mode = mode
        }),
        Options.Create(aiOptions));

    var results = new List<EvalResult>();

    foreach (var g in golden)
    {
        var hits = (await search.SearchAsync(g.Query, K, CancellationToken.None)).ToList();

        int idx = hits.FindIndex(h => $"{h.Title} ({h.Year})" == g.Expected);
        int? rank = idx >= 0 ? idx + 1 : null;

        results.Add(new EvalResult(g, rank, Fame(voteRank[g.Expected])));

        if (rank is null) // Only total misses; the summary tables carry the rest.
        {
            Console.WriteLine(
                $"[{g.Type ?? "?"} | {Fame(voteRank[g.Expected])}] \"{g.Query}\"\n" +
                $"   expected: {g.Expected} | rank: miss\n" +
                $"   got: {string.Join(" | ", hits.Take(3).Select(h => $"{h.Title} ({h.Year}) {h.Score:F3}"))}\n");
        }
    }

    recallRuns.Add((mode, weight, results.Count(r => r.Rank.HasValue)));

    Console.WriteLine("\n---------- OVERALL ----------");
    PrintMetrics("Overall", results);
    PrintMetrics("Excl. meta", results.Where(r => r.Item.Type != "meta").ToList());
    PrintGroups("BY TYPE", results, r => r.Item.Type ?? "Unspecified");
    PrintGroups("BY FAME", results, r => r.Fame);
    PrintGroups("BY SPLIT", results, r => r.Item.Split ?? "tune");
}

foreach (var g in recallRuns.GroupBy(r => r.Mode))
    if (g.Select(r => r.Found).Distinct().Count() > 1)
        Console.WriteLine($"WARNING: recall@50 differs across weights in mode {g.Key}: the candidate pool is not fixed.");

// Diagnose misses using raw film + best chunk similarity, without popularity.
if (bool.TryParse(cfg["Eval:Diagnose"], out var diagnose) && diagnose)
{
    Console.WriteLine("\n========== DIAGNOSE (Combined, w=0) ==========");

    var svc = new FilmSearchService(
        db,
        embedder,
        Options.Create(new SearchOptions
        {
            PopularityWeight = 0,
            Mode = SearchMode.Combined
        }),
        Options.Create(aiOptions));

    foreach (var g in golden)
    {
        var hits = await svc.SearchAsync(g.Query, 50, CancellationToken.None);

        if (hits.Any(h => $"{h.Title} ({h.Year})" == g.Expected))
            continue; // Misses only.

        var qv = new Vector(
            (await embedder.GenerateAsync(
                [$"{aiOptions.QueryPrefix}{g.Query}"]))[0].Vector.ToArray());

        var rows = (await db.Films
            .AsNoTracking()
            .Where(f => f.Embedding != null)
            .Select(f => new
            {
                f.Title,
                f.Year,
                f.WikipediaTitle,
                Chunks = f.Chunks.Count(),
                FilmD = f.Embedding!.CosineDistance(qv),
                ChunkD = f.Chunks
                    .Where(c => c.Embedding != null)
                    .Min(c => (double?)c.Embedding!.CosineDistance(qv))
            })
            .ToListAsync())
            .Select(r => (
                r.Title,
                r.Year,
                r.WikipediaTitle,
                r.Chunks,
                D: Math.Min(r.FilmD, r.ChunkD ?? r.FilmD)
            ))
            .OrderBy(r => r.D)
            .ToList();

        int trueRankIndex = rows.FindIndex(
            r => $"{r.Title} ({r.Year})" == g.Expected);

        if (trueRankIndex < 0)
        {
            Console.WriteLine($"{g.Expected}: NO EMBEDDING FOUND IN DATABASE");
            continue;
        }

        var e = rows[trueRankIndex];

        Console.WriteLine(
            $"{g.Expected}: true rank {trueRankIndex + 1}/{rows.Count} | " +
            $"chunks {e.Chunks} | article '{e.WikipediaTitle}' | " +
            $"best sim {1 - e.D:F3} vs top-1 " +
            $"{1 - rows[0].D:F3} ({rows[0].Title})");
    }
}

// ---- helpers ----

static string Fame(int voteRank) =>
    voteRank <= 500 ? "1-famous" : voteRank <= 2000 ? "2-mid" : "3-obscure";

static void PrintGroups(string title, List<EvalResult> results, Func<EvalResult, string> key)
{
    Console.WriteLine($"\n---------- {title} ----------");

    foreach (var g in results.GroupBy(key).OrderBy(g => g.Key))
        PrintMetrics(g.Key, g.ToList());
}

static void PrintMetrics(string label, List<EvalResult> data)
{
    int total = data.Count;

    if (total == 0)
    {
        Console.WriteLine($"{label,-17} No queries to evaluate.");
        return;
    }

    string P(int n) => $"{(double)n / total * 100,5:F1}% ({n,2}/{total,-2})";

    int top1 = data.Count(r => r.Rank == 1);
    int top5 = data.Count(r => r.Rank <= 5);
    int top10 = data.Count(r => r.Rank <= 10);
    int top50 = data.Count(r => r.Rank.HasValue);

    double mrr = data.Average(r => r.Rank is <= 10 ? 1.0 / r.Rank.Value : 0.0);

    Console.WriteLine(
        $"{label,-17} | Top-1: {P(top1)} | Top-5: {P(top5)} | Top-10: {P(top10)} | Recall@50: {P(top50)} | MRR@10: {mrr,5:F3}");
}

record GoldenItem(string Query, string Expected, string? Type, string? Split);

record EvalResult(GoldenItem Item, int? Rank, string Fame);
