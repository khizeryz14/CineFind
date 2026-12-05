using System.Text.Json;
using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using OllamaSharp;

var cfg = new ConfigurationBuilder()
    .AddUserSecrets<Program>()
    .AddEnvironmentVariables()
    .Build();

var dbOptions = new DbContextOptionsBuilder<CineFindDbContext>()
    .UseNpgsql(
        cfg.GetConnectionString("Default"),
        n => n.UseVector())
    .Options;

await using var db = new CineFindDbContext(dbOptions);

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(
        new Uri(cfg["Ai:OllamaUrl"] ?? "http://localhost:11434"),
        cfg["Ai:EmbeddingModel"] ?? "nomic-embed-text");

Console.WriteLine(
    $"Embedding model: {cfg["Ai:EmbeddingModel"] ?? "nomic-embed-text"}");

var goldenPath = args.FirstOrDefault() ?? "eval/golden.json";

var golden = JsonSerializer.Deserialize<List<GoldenItem>>(
    File.ReadAllText(goldenPath),
    new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    }) ?? [];

Console.WriteLine($"Golden dataset: {golden.Count} queries");

// Validate expected movie labels against the database.
var known = (await db.Films
        .Select(f => new { f.Title, f.Year })
        .ToListAsync())
    .Select(f => $"{f.Title} ({f.Year})")
    .ToHashSet();

var unknown = golden
    .Where(g => !known.Contains(g.Expected))
    .ToList();

foreach (var u in unknown)
{
    Console.WriteLine(
        $"LABEL NOT IN DB: {u.Expected} (query: \"{u.Query}\")");
}

if (unknown.Count > 0)
{
    Console.WriteLine(
        $"\n{unknown.Count} golden item(s) have labels missing from the database. Fix them and re-run.");

    return;
}

SearchMode[] modes = [SearchMode.FilmOnly, SearchMode.ChunksOnly, SearchMode.Combined];
double[] weights = [0.00, 0.08];

const int K = 50;

foreach (var mode in modes)
foreach (double weight in weights)
{
    Console.WriteLine(
        $"\n========== MODE: {mode} | W: {weight:F2} ==========");

    IFilmSearchService search = new FilmSearchService(
        db,
        embedder,
        Options.Create(new SearchOptions
        {
            PopularityWeight = weight,
            Mode = mode
        }));

    var results = new List<EvalResult>();

    // Run every golden query through the search service.
    foreach (var g in golden)
    {
        var hits = (await search.SearchAsync(
            g.Query,
            K,
            CancellationToken.None)).ToList();

        int idx = hits.FindIndex(h =>
            $"{h.Title} ({h.Year})" == g.Expected);

        int? rank = idx >= 0 ? idx + 1 : null;

        results.Add(new EvalResult(g, rank));

        // Show queries where the expected movie is outside the top 3.
        if (rank is null or > 3)
        {
            Console.WriteLine(
                $"[{g.Type ?? "Unspecified"}] \"{g.Query}\"\n" +
                $"   expected: {g.Expected} | rank: {rank?.ToString() ?? "miss"}\n" +
                $"   got: {string.Join(" | ", hits.Take(3).Select(h => $"{h.Title} ({h.Year}) {h.Score:F3}"))}\n");
        }
    }

    // Overall evaluation.
    Console.WriteLine("\n---------- OVERALL RESULTS ----------");
    PrintMetrics("Overall", results);

    // Evaluation grouped by query type.
    Console.WriteLine("\n---------- RESULTS BY TYPE ----------");

    var groups = results
        .GroupBy(r => r.Item.Type ?? "Unspecified")
        .OrderBy(g => g.Key);

    foreach (var group in groups)
    {
        PrintMetrics(group.Key, group.ToList());
    }
}

// Calculate Top-1, Top-5, Top-10, Recall@50 and MRR@10.
static void PrintMetrics(string label, List<EvalResult> data)
{
    int total = data.Count;

    if (total == 0)
    {
        Console.WriteLine($"{label,-15} No queries to evaluate.");
        return;
    }

    double Pct(int n) => (double)n / total * 100;

    int top1 = data.Count(r => r.Rank == 1);

    int top5 = data.Count(r =>
        r.Rank.HasValue && r.Rank.Value <= 5);

    int top10 = data.Count(r =>
        r.Rank.HasValue && r.Rank.Value <= 10);

    int top50 = data.Count(r => r.Rank.HasValue);

    double mrr = data.Average(r =>
        r.Rank is <= 10
            ? 1.0 / r.Rank.Value
            : 0.0);

    Console.WriteLine(
        $"{label,-15} | N: {total,3} | " +
        $"Top-1: {Pct(top1),5:F1}% | " +
        $"Top-5: {Pct(top5),5:F1}% | " +
        $"Top-10: {Pct(top10),5:F1}% | " +
        $"Recall@50: {Pct(top50),5:F1}% | " +
        $"MRR@10: {mrr,5:F3}");
}

record GoldenItem(string Query, string Expected, string? Type);

record EvalResult(GoldenItem Item, int? Rank);