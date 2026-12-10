namespace CineFind.Core.Search;

public sealed record Candidate(
    int TmdbId, string Title, int? Year, int VoteCount,
    double FilmDistance, double? ChunkDistance);

public static class Reranker
{
    public static double Distance(SearchMode mode, double filmDistance, double? chunkDistance) => mode switch
    {
        SearchMode.FilmOnly => filmDistance,
        SearchMode.ChunksOnly => chunkDistance!.Value,
        _ => Math.Min(filmDistance, chunkDistance ?? filmDistance)
    };

    public static double Score(double distance, int voteCount, double weight) =>
        (1.0 - distance) + weight * Math.Log10(Math.Max(voteCount, 1));

    /// Reorders an already-chosen pool. It never adds candidates; popularity cannot change pool membership.
    public static List<SearchHit> Rerank(IEnumerable<Candidate> pool, SearchMode mode, double weight, int limit) =>
        pool.Select(c =>
            {
                var d = Distance(mode, c.FilmDistance, c.ChunkDistance);
                return new SearchHit(c.TmdbId, c.Title, c.Year, Score(d, c.VoteCount, weight), 1.0 - d);
            })
            .OrderByDescending(h => h.Score)
            .Take(limit)
            .ToList();
}