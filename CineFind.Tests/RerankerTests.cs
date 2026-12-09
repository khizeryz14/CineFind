using CineFind.Core.Search;

namespace CineFind.Tests;

public class RerankerTests
{
    private static Candidate C(int id, double dist, int votes, double? chunk = null) =>
        new(id, $"Film {id}", 2000, votes, dist, chunk);

    [Fact]
    public void Score_MatchesFormula()
    {
        // (1 - 0.2) + 0.04 * log10(1000) = 0.8 + 0.12
        Assert.Equal(0.92, Reranker.Score(0.2, 1000, 0.04), 10);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1)]
    public void Score_NonPositiveVotes_ContributeNothing(int votes)
    {
        Assert.Equal(0.8, Reranker.Score(0.2, votes, 0.04), 10);
    }

    [Fact]
    public void Distance_PerMode()
    {
        Assert.Equal(0.5, Reranker.Distance(SearchMode.FilmOnly, 0.5, 0.1));
        Assert.Equal(0.1, Reranker.Distance(SearchMode.ChunksOnly, 0.5, 0.1));
        Assert.Equal(0.1, Reranker.Distance(SearchMode.Combined, 0.5, 0.1));
        Assert.Equal(0.3, Reranker.Distance(SearchMode.Combined, 0.3, 0.4));
        Assert.Equal(0.5, Reranker.Distance(SearchMode.Combined, 0.5, null)); // no chunks: falls back to film
    }

    [Fact]
    public void WeightZero_OrdersByDistanceOnly()
    {
        var pool = new[] { C(1, 0.30, 10), C(2, 0.32, 100_000), C(3, 0.10, 5) };
        var ids = Reranker.Rerank(pool, SearchMode.FilmOnly, 0, 3).Select(h => h.TmdbId);
        Assert.Equal(new[] { 3, 1, 2 }, ids);
    }

    [Fact]
    public void Popularity_ReordersWithinPool()
    {
        var pool = new[] { C(1, 0.30, 10), C(2, 0.32, 100_000) };

        Assert.Equal(1, Reranker.Rerank(pool, SearchMode.FilmOnly, 0.0, 2)[0].TmdbId);
        Assert.Equal(2, Reranker.Rerank(pool, SearchMode.FilmOnly, 0.04, 2)[0].TmdbId);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.02)]
    [InlineData(0.04)]
    [InlineData(0.08)]
    [InlineData(1.0)]
    public void Rerank_IsAPermutationOfThePool_ForAnyWeight(double weight)
    {
        // Pool-fixing invariant at the pure level: weight changes order, never membership.
        var rnd = new Random(42);
        var pool = Enumerable.Range(1, 50)
            .Select(i => C(i, 0.10 + i * 0.005, rnd.Next(1, 30_000)))
            .ToList();

        var hits = Reranker.Rerank(pool, SearchMode.FilmOnly, weight, 50);

        Assert.Equal(pool.Select(c => c.TmdbId).Order(), hits.Select(h => h.TmdbId).Order());
    }

    [Fact]
    public void Rerank_RespectsLimit_AndReturnsSubsetOfPool()
    {
        var pool = Enumerable.Range(1, 20).Select(i => C(i, 0.1 + i * 0.01, i * 100)).ToList();
        var hits = Reranker.Rerank(pool, SearchMode.FilmOnly, 0.04, 5);

        Assert.Equal(5, hits.Count);
        Assert.All(hits, h => Assert.Contains(pool, c => c.TmdbId == h.TmdbId));
    }

    [Fact]
    public void Rerank_EqualScores_KeepPoolOrder()
    {
        var pool = new[] { C(7, 0.2, 100), C(3, 0.2, 100), C(9, 0.2, 100) };
        var ids = Reranker.Rerank(pool, SearchMode.FilmOnly, 0.04, 3).Select(h => h.TmdbId);
        Assert.Equal(new[] { 7, 3, 9 }, ids);
    }
}