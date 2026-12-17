using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace CineFind.Core.Search;

/// Centroid: one query vector = mean of the seed vectors. MaxSim: distance = min over the seeds' distances.
public enum TasteAggregation { Centroid, MaxSim }

public class TasteOptions
{
    /// Untuned starting point; "similar" should favour fame less than "what's that movie". Sweep it in the taste eval.
    /// Same weight as search (D-19, D-46): mainly keeps very obscure films out of recommendations.
    public double PopularityWeight { get; set; } = 0.04;
    public int PoolSize { get; set; } = 50;
    public int MaxSeeds { get; set; } = 4;
    public TasteAggregation Aggregation { get; set; } = TasteAggregation.Centroid;
}

public sealed record TasteHit(
    int TmdbId, string Title, int? Year, double Score, double Similarity,
    string[] Genres, string[] Directors, string? PosterPath, string? Overview, string? WikipediaTitle,
    int BecauseTmdbId, string BecauseTitle,
    string[] SharedGenres, string[] SharedDirectors, string[] SharedKeywords);

/// RejectedSeeds: ids that are unknown or have no vector for the configured model.
/// SeedsCancelOut: (Centroid only) the seed vectors average to (almost) zero, so there is no taste direction.
public sealed record TasteResult(IReadOnlyList<TasteHit> Hits, IReadOnlyList<int> RejectedSeeds, bool SeedsCancelOut);

public interface ITasteService
{
    Task<TasteResult> RecommendAsync(IReadOnlyList<int> seedTmdbIds, int limit, bool excludeFranchise, CancellationToken ct);
}

public class TasteService(
    CineFindDbContext db,
    IOptions<TasteOptions> options,
    IOptions<AiOptions> ai) : ITasteService
{
    private const int MaxSlots = 4;   // MaxSim computes the exact min distance in SQL with a fixed number of seed slots

    public async Task<TasteResult> RecommendAsync(
        IReadOnlyList<int> seedTmdbIds, int limit, bool excludeFranchise, CancellationToken ct)
    {
        var opt = options.Value;
        limit = Math.Clamp(limit, 1, 50);
        var model = ai.Value.EmbeddingModel;
        var ids = seedTmdbIds.Distinct().ToList();

        var seeds = await db.Films.AsNoTracking()
            .Where(f => ids.Contains(f.TmdbId) && f.Embedding != null && f.EmbeddingModel == model)
            .Select(f => new { f.TmdbId, f.Title, f.FranchiseId, f.Genres, f.Directors, f.Keywords, f.Embedding })
            .ToListAsync(ct);

        var rejected = ids.Except(seeds.Select(s => s.TmdbId)).ToList();
        if (rejected.Count > 0 || seeds.Count == 0) return new TasteResult([], rejected, false);

        var seedVectors = seeds.Select(s => s.Embedding!.ToArray()).ToList();

        Vector? centroidVector = null;
        if (opt.Aggregation == TasteAggregation.Centroid)
        {
            var centroid = TasteVector.Centroid(seedVectors);
            if (centroid is null) return new TasteResult([], [], true);
            centroidVector = new Vector(centroid);
        }
        else if (seeds.Count > MaxSlots)
            throw new ArgumentException($"MaxSim supports at most {MaxSlots} seeds.");

        // MaxSim slots: unused slots repeat the last seed, which leaves the min unchanged.
        Vector Slot(int i) => new(seedVectors[Math.Min(i, seedVectors.Count - 1)]);
        var v0 = Slot(0); var v1 = Slot(1); var v2 = Slot(2); var v3 = Slot(3);
        var qv = centroidVector ?? v0;

        var seedIds = seeds.Select(s => s.TmdbId).ToList();
        // FranchiseId: null = not fetched, 0 = TMDB lists none, >0 = collection id. Only real collections exclude.
        var franchiseIds = excludeFranchise
            ? seeds.Where(s => s.FranchiseId > 0).Select(s => s.FranchiseId!.Value).Distinct().ToList()
            : new List<int>();

        // Seeds and their franchises are removed BEFORE the pool is cut, so they cannot eat pool slots.
        // The pool is still chosen by distance only; popularity (Reranker) only reorders it.
        var baseQuery = db.Films.AsNoTracking()
            .Where(f => f.Embedding != null && f.EmbeddingModel == model && !seedIds.Contains(f.TmdbId))
            .Where(f => f.FranchiseId == null || !franchiseIds.Contains(f.FranchiseId.Value));

        var scored = opt.Aggregation == TasteAggregation.MaxSim
            ? baseQuery.Select(f => new
            {
                f.TmdbId, f.Title, f.Year, f.VoteCount,
                Distance = Math.Min(
                    Math.Min(f.Embedding!.CosineDistance(v0), f.Embedding!.CosineDistance(v1)),
                    Math.Min(f.Embedding!.CosineDistance(v2), f.Embedding!.CosineDistance(v3)))
            })
            : baseQuery.Select(f => new
            {
                f.TmdbId, f.Title, f.Year, f.VoteCount,
                Distance = f.Embedding!.CosineDistance(qv)
            });

        var pool = await scored
            .OrderBy(x => x.Distance)
            .Take(Math.Max(opt.PoolSize, limit))
            .ToListAsync(ct);

        var ranked = Reranker.Rerank(
            pool.Select(x => new Candidate(x.TmdbId, x.Title, x.Year, x.VoteCount, x.Distance, null)),
            SearchMode.FilmOnly, opt.PopularityWeight, limit);

        if (ranked.Count == 0) return new TasteResult([], [], false);

        // Display data and the "because you picked ..." explanation for the final hits only.
        var hitIds = ranked.Select(h => h.TmdbId).ToList();
        var details = await db.Films.AsNoTracking()
            .Where(f => hitIds.Contains(f.TmdbId))
            .Select(f => new { f.TmdbId, f.Genres, f.Directors, f.Keywords, f.Overview, f.PosterPath, f.WikipediaTitle, f.Embedding })
            .ToDictionaryAsync(f => f.TmdbId, ct);

        var hits = new List<TasteHit>(ranked.Count);
        foreach (var h in ranked)
        {
            var d = details[h.TmdbId];
            var vec = d.Embedding!.ToArray();

            var nearest = 0;
            var best = double.MinValue;
            for (int i = 0; i < seeds.Count; i++)
            {
                var c = TasteVector.Cosine(vec, seedVectors[i]);
                if (c > best) { best = c; nearest = i; }
            }
            var seed = seeds[nearest];

            hits.Add(new TasteHit(
                h.TmdbId, h.Title, h.Year, h.Score, h.Similarity,
                d.Genres, d.Directors,
                string.IsNullOrEmpty(d.PosterPath) ? null : d.PosterPath,
                string.IsNullOrWhiteSpace(d.Overview) ? null : d.Overview,
                d.WikipediaTitle,
                seed.TmdbId, seed.Title,
                Shared(d.Genres, seed.Genres), Shared(d.Directors, seed.Directors), Shared(d.Keywords, seed.Keywords)));
        }

        return new TasteResult(hits, [], false);
    }

    private static string[] Shared(string[] a, string[] b) =>
        a.Intersect(b, StringComparer.OrdinalIgnoreCase).ToArray();
}