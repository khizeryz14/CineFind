
using System.Text.Json;
using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OllamaSharp;
using Pgvector.EntityFrameworkCore;

var cfg = new ConfigurationBuilder()
    .AddUserSecrets<Program>()
    .Build();

var options = new DbContextOptionsBuilder<CineFindDbContext>()
    .UseNpgsql(
        cfg.GetConnectionString("Default"),
        n => n.UseVector())
    .Options;

await using var db = new CineFindDbContext(options);

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(
        new Uri(cfg["Ai:OllamaUrl"] ?? "http://localhost:11434"),
        cfg["Ai:EmbeddingModel"] ?? "nomic-embed-text");

IFilmSearchService search = new FilmSearchService(db, embedder);

var goldenPath = args.FirstOrDefault() ?? "eval/golden.json";

var golden = JsonSerializer.Deserialize<List<GoldenItem>>(
    File.ReadAllText(goldenPath),
    new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    }) ?? [];

var known = (await db.Films.Select(f => new { f.Title, f.Year }).ToListAsync())
    .Select(f => $"{f.Title} ({f.Year})")
    .ToHashSet();

var unknown = golden.Where(g => !known.Contains(g.Expected)).ToList();
foreach (var u in unknown)
    Console.WriteLine($"LABEL NOT IN DB: {u.Expected}  (query: \"{u.Query}\")");
if (unknown.Count > 0)
{
    Console.WriteLine($"\n{unknown.Count} golden item(s) have labels that aren't in the database. Fix them and re-run.");
    return;
}

const int K = 10;

var results = new List<EvalResult>();

// Run every test query against the search service.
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

    // Show every query where the expected movie was not ranked first.
    if (rank is null or > 1)
    {
        Console.WriteLine(
            $"[{g.Type}] \"{g.Query}\"\n" +
            $"   expected: {g.Expected} | rank: {rank?.ToString() ?? "miss"}\n" +
            $"   got: {string.Join(" | ", hits.Take(3).Select(h => $"{h.Title} ({h.Year}) {h.Score:F3}"))}\n");
    }
}

// Calculate and print overall metrics.
Console.WriteLine("\n========== OVERALL RESULTS ==========");
PrintMetrics("Overall", results);

// Calculate and print metrics separately for each query type.
Console.WriteLine("\n========== RESULTS BY TYPE ==========");

var groups = results
    .GroupBy(r => r.Item.Type ?? "Unspecified")
    .OrderBy(g => g.Key);

foreach (var group in groups)
{
    PrintMetrics(group.Key, group.ToList());
}

// Prints Top-1, Top-5 and MRR@10 for a collection of queries.
static void PrintMetrics(string label, List<EvalResult> data)
{
    int total = data.Count;

    if (total == 0)
    {
        Console.WriteLine($"{label,-15} No queries to evaluate.");
        return;
    }

    int top1 = data.Count(r => r.Rank == 1);

    int top5 = data.Count(r =>
        r.Rank.HasValue && r.Rank.Value <= 5);

    double mrr = data.Average(r =>
        r.Rank.HasValue
            ? 1.0 / r.Rank.Value
            : 0.0);

    double top1Accuracy = (double)top1 / total * 100;
    double top5Accuracy = (double)top5 / total * 100;

    Console.WriteLine(
        $"{label,-15} | " +
        $"N: {total,3} | " +
        $"Top-1: {top1Accuracy,6:F2}% | " +
        $"Top-5: {top5Accuracy,6:F2}% | " +
        $"MRR@10: {mrr,6:F3}");
}

record GoldenItem(string Query, string Expected, string? Type);

record EvalResult(GoldenItem Item, int? Rank);
