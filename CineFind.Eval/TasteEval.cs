using System.Text.Json;
using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

public sealed record TasteItem(List<string> Seeds, List<string> Acceptable, string? Type, string? Split);

/// Taste eval: for each seed set, does the recommender surface films a human would accept?
/// Run: Eval__Task=taste dotnet run --project CineFind.Eval -- eval/taste-golden.json
public static class TasteEval
{
    private const int K = 50;   // equals the service pool size, so hit@50 must not change with the popularity weight

    private sealed record Set(TasteItem Item, int[] SeedIds, HashSet<int> Acceptable, HashSet<int> SeedFranchises);
    private sealed record SetResult(Set Set, int? FirstRank, int Found20, double? Contam10, List<string> Top3);

    public static async Task<int> RunAsync(CineFindDbContext db, AiOptions ai, IConfiguration cfg, string path)
    {
        var items = JsonSerializer.Deserialize<List<TasteItem>>(
                        File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidOperationException($"{path} is empty or invalid.");

        var model = ai.EmbeddingModel;
        var films = await db.Films.AsNoTracking()
            .OrderByDescending(f => f.VoteCount)
            .Select(f => new
            {
                f.TmdbId, f.Title, f.Year, f.FranchiseId,
                Embedded = f.Embedding != null && f.EmbeddingModel == model
            })
            .ToListAsync();

        var idByTitle = new Dictionary<string, int>();       // first (most-voted) film wins on duplicate titles
        var titleOf = new Dictionary<int, string>();
        var franchise = new Dictionary<int, int>();
        var embedded = new HashSet<int>();
        foreach (var f in films)
        {
            var label = $"{f.Title} ({f.Year})";
            idByTitle.TryAdd(label, f.TmdbId);
            titleOf[f.TmdbId] = label;
            franchise[f.TmdbId] = f.FranchiseId ?? 0;
            if (f.Embedded) embedded.Add(f.TmdbId);
        }

        // ---- label guard ----
        var problems = new List<string>();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var tag = $"set {i + 1} [{string.Join(" + ", it.Seeds)}]";
            if (it.Seeds.Count is < 1 or > 4) problems.Add($"{tag}: needs 1-4 seeds");
            if (it.Acceptable.Count < 3) problems.Add($"{tag}: needs at least 3 acceptable films");
            if (it.Split is not (null or "tune" or "test")) problems.Add($"{tag}: split must be tune or test");
            if (it.Seeds.Intersect(it.Acceptable).Any()) problems.Add($"{tag}: a seed is also listed as acceptable");

            foreach (var t in it.Seeds.Concat(it.Acceptable))
                if (!idByTitle.ContainsKey(t)) problems.Add($"{tag}: LABEL NOT IN DB: {t}");
            foreach (var t in it.Seeds)
                if (idByTitle.TryGetValue(t, out var id) && !embedded.Contains(id))
                    problems.Add($"{tag}: seed has no vector for model {model}: {t}");
        }
        foreach (var dup in items.GroupBy(i => string.Join("|", i.Seeds.Order())).Where(g => g.Count() > 1))
            problems.Add($"duplicate seed set: {dup.Key}");

        if (problems.Count > 0)
        {
            problems.ForEach(Console.WriteLine);
            Console.WriteLine($"\n{problems.Count} problem(s) in {path}. Fix them and re-run.");
            return 1;
        }

        var splitFilter = cfg["Eval:Split"];
        var sets = items
            .Where(g => string.IsNullOrWhiteSpace(splitFilter) ||
                        string.Equals(g.Split ?? "tune", splitFilter, StringComparison.OrdinalIgnoreCase))
            .Select(it =>
            {
                var seedIds = it.Seeds.Select(t => idByTitle[t]).ToArray();
                return new Set(it, seedIds,
                    it.Acceptable.Select(t => idByTitle[t]).ToHashSet(),
                    seedIds.Select(id => franchise[id]).Where(x => x > 0).ToHashSet());
            }).ToList();

        Console.WriteLine($"Embedding model: {model}");
        Console.WriteLine($"Taste golden set: {sets.Count} seed sets" +
                          (string.IsNullOrWhiteSpace(splitFilter) ? "" : $" (split: {splitFilter})"));
        var unfetched = films.Count(f => f.FranchiseId == null);
        if (unfetched > 0)
            Console.WriteLine($"WARNING: {unfetched} films have no franchise data yet (run --Mode=franchise).");

        bool diagnose = bool.TryParse(cfg["Eval:Diagnose"], out var d) && d;

        // ---- baseline: most-voted films that are not seeds (what a lazy recommender would do) ----
        Console.WriteLine("\n========== BASELINE: most popular films, seeds excluded ==========");
        var baseline = sets.Select(s => Score(s,
            films.Where(f => f.Embedded && !s.SeedIds.Contains(f.TmdbId)).Take(K).Select(f => f.TmdbId).ToList(),
            franchise, titleOf)).ToList();
        PrintAll(baseline, false);

        // ---- matrix ----
        var matrix = new (TasteAggregation Agg, double W, bool Excl)[]
        {
            (TasteAggregation.Centroid, 0.00, true), (TasteAggregation.Centroid, 0.02, true), (TasteAggregation.Centroid, 0.04, true),
            (TasteAggregation.MaxSim,   0.00, true), (TasteAggregation.MaxSim,   0.02, true), (TasteAggregation.MaxSim,   0.04, true),
            (TasteAggregation.Centroid, 0.02, false), (TasteAggregation.MaxSim, 0.02, false)
        };

        var hit50 = new List<(TasteAggregation Agg, bool Excl, double W, int Found)>();

        foreach (var (agg, w, excl) in matrix)
        {
            Console.WriteLine($"\n========== {agg} | w={w:F2} | franchise exclusion {(excl ? "ON" : "OFF")} ==========");

            var svc = new TasteService(db,
                Options.Create(new TasteOptions { Aggregation = agg, PopularityWeight = w, PoolSize = K }),
                Options.Create(ai));

            var results = new List<SetResult>();
            foreach (var s in sets)
            {
                var r = await svc.RecommendAsync(s.SeedIds, K, excl, CancellationToken.None);
                if (r.RejectedSeeds.Count > 0 || r.SeedsCancelOut)
                {
                    Console.WriteLine($"SKIPPED [{string.Join(" + ", s.Item.Seeds)}]: " +
                                      (r.SeedsCancelOut ? "seeds cancel out" : $"rejected seeds {string.Join(",", r.RejectedSeeds)}"));
                    continue;
                }
                results.Add(Score(s, r.Hits.Select(h => h.TmdbId).ToList(), franchise, titleOf));
            }

            hit50.Add((agg, excl, w, results.Count(x => x.FirstRank.HasValue)));
            PrintAll(results, diagnose);
        }

        foreach (var g in hit50.GroupBy(x => (x.Agg, x.Excl)))
            if (g.Select(x => x.Found).Distinct().Count() > 1)
                Console.WriteLine($"WARNING: hit@50 differs across weights for {g.Key.Agg} (exclusion {(g.Key.Excl ? "on" : "off")}): the pool is not fixed.");

        return 0;
    }

    private static SetResult Score(Set s, List<int> ids, Dictionary<int, int> franchise, Dictionary<int, string> titleOf)
    {
        int idx = ids.FindIndex(s.Acceptable.Contains);
        int found20 = ids.Take(20).Count(s.Acceptable.Contains);
        double? contam = s.SeedFranchises.Count == 0 || ids.Count == 0
            ? null
            : (double)ids.Take(10).Count(id => s.SeedFranchises.Contains(franchise[id])) / Math.Min(10, ids.Count);
        return new SetResult(s, idx >= 0 ? idx + 1 : null, found20, contam,
            ids.Take(3).Select(id => titleOf[id]).ToList());
    }

    private static void PrintAll(List<SetResult> results, bool diagnose)
    {
        Print("Overall", results);
        Console.WriteLine("-- by split");
        foreach (var g in results.GroupBy(r => r.Set.Item.Split ?? "tune").OrderBy(g => g.Key)) Print(g.Key, g.ToList());
        Console.WriteLine("-- by type");
        foreach (var g in results.GroupBy(r => r.Set.Item.Type ?? "?").OrderBy(g => g.Key)) Print(g.Key, g.ToList());

        if (!diagnose) return;
        foreach (var r in results.Where(r => !(r.FirstRank <= 10)))
            Console.WriteLine($"MISS [{string.Join(" + ", r.Set.Item.Seeds)}] first acceptable at {(r.FirstRank?.ToString() ?? "none")} | got: {string.Join(" | ", r.Top3)}");
    }

    private static void Print(string label, List<SetResult> d)
    {
        if (d.Count == 0) { Console.WriteLine($"{label,-10} no sets"); return; }

        int n = d.Count;
        int hit10 = d.Count(r => r.FirstRank <= 10);
        int hit50 = d.Count(r => r.FirstRank.HasValue);
        double mrr = d.Average(r => r.FirstRank is <= 10 ? 1.0 / r.FirstRank.Value : 0.0);
        double rec20 = d.Average(r => (double)r.Found20 / r.Set.Acceptable.Count);
        var contam = d.Where(r => r.Contam10.HasValue).ToList();
        var c = contam.Count == 0 ? "n/a" : $"{contam.Average(r => r.Contam10!.Value) * 100:F1}% ({contam.Count} sets)";

        Console.WriteLine(
            $"{label,-10} | hit@10 {(double)hit10 / n * 100,5:F1}% ({hit10,2}/{n,-2}) | MRR@10 {mrr,5:F3} | recall@20 {rec20 * 100,5:F1}% | hit@50 {(double)hit50 / n * 100,5:F1}% | franchise in top-10: {c}");
    }
}