using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.Extensions.Options;

namespace CineFind.Tests;

// Seed (angles from the query; distance = 1 - cos):
//  1 A  film 5     votes 10
//  2 B  film 15    votes 100k
//  3 C  film 60    votes 5M          (far but hugely popular)
//  4 D  film 80    Lead chunk 2      (rescued by chunk in Combined)
//  5 E  film 70    "Cast" chunk 0    (section not searched)
//  6 F  film 0     other model       (invisible)
//  7 G  no film vector, Lead chunk 0 (invisible)
//  8 H  film 75    Lead chunk 0, other model (chunk ignored)
public class SearchIntegrationTests(PgFixture pg) : IClassFixture<PgFixture>
{
    private async Task<IReadOnlyList<SearchHit>> Hits(
        SearchMode mode, double w, int pool = 50, int limit = 50, string model = PgFixture.Model, bool details = false)
    {
        await using var db = pg.NewDb();
        var svc = new FilmSearchService(
            db, new FixedEmbedder(),
            Options.Create(new SearchOptions { Mode = mode, PopularityWeight = w, PoolSize = pool, IncludeDetails = details }),
            Options.Create(new AiOptions { EmbeddingModel = model, QueryPrefix = "" }));
        return await svc.SearchAsync("any query", limit, CancellationToken.None);
    }

    private async Task<int[]> Ids(SearchMode mode, double w, int pool = 50, int limit = 50, string model = PgFixture.Model) =>
        (await Hits(mode, w, pool, limit, model)).Select(h => h.TmdbId).ToArray();

    [DockerFact]
    public async Task Combined_OrdersByMinDistance_AndHidesInvisibleRows()
    {
        // F (other model) and G (no film vector) never appear; E/H chunks do not rescue them.
        Assert.Equal(new[] { 4, 1, 2, 3, 5, 8 }, await Ids(SearchMode.Combined, 0));
    }

    [DockerFact]
    public async Task FilmOnly_IgnoresChunks()
    {
        Assert.Equal(new[] { 1, 2, 3, 5, 8, 4 }, await Ids(SearchMode.FilmOnly, 0));
    }

    [DockerFact]
    public async Task ChunksOnly_UsesOnlyEligibleChunks()
    {
        Assert.Equal(new[] { 4 }, await Ids(SearchMode.ChunksOnly, 0));
    }

    [DockerFact]
    public async Task Search_ScansOnlyConfiguredModel()
    {
        // Same data, other model configured: only F is visible (H's film row is on the test model).
        Assert.Equal(new[] { 6 }, await Ids(SearchMode.Combined, 0, model: "other"));
    }

    [DockerTheory]
    [InlineData(0.0)]
    [InlineData(0.04)]
    [InlineData(10.0)]
    public async Task Pool_IsFixedBeforePopularity(double w)
    {
        // Pool of 3 = D, A, B by distance. C (5M votes) must stay out even at an absurd weight.
        var ids = await Ids(SearchMode.Combined, w, pool: 3, limit: 3);

        Assert.Equal(new[] { 1, 2, 4 }, ids.Order());
    }

    [DockerFact]
    public async Task Rerank_ReordersWithinPool_ByPopularity()
    {
        Assert.Equal(new[] { 4, 1, 2 }, await Ids(SearchMode.Combined, 0.0, pool: 3, limit: 3));
        Assert.Equal(new[] { 2, 4, 1 }, await Ids(SearchMode.Combined, 0.04, pool: 3, limit: 3));
    }

    [DockerFact]
    public async Task Score_IsSimilarityPlusLogVotes()
    {
        var b = (await Hits(SearchMode.Combined, 0.04, pool: 3, limit: 3)).Single(h => h.TmdbId == 2);

        // cos(15 deg) + 0.04 * log10(100000)
        Assert.Equal(Math.Cos(15 * Math.PI / 180) + 0.04 * 5, b.Score, 3);
    }

        [DockerFact]
    public async Task Details_UseBestChunk_AndFilmMetadata_WhenEnabled()
    {
        var d = (await Hits(SearchMode.Combined, 0, details: true)).Single(h => h.TmdbId == 4);

        Assert.Equal("Lead", d.MatchedSection);                 // 2 deg beats the 30 deg Plot chunk
        Assert.Equal("best lead chunk", d.MatchedExcerpt);
        Assert.Equal("D (film)", d.WikipediaTitle);
        Assert.Equal(new[] { "Drama" }, d.Genres);
        Assert.Equal(new[] { "Dir D" }, d.Directors);
        Assert.Equal("Overview D.", d.Overview);
        Assert.Equal("/d.jpg", d.PosterPath);
    }

    [DockerFact]
    public async Task Details_FilmWithoutChunks_HasMetadataButNoExcerpt()
    {
        var b = (await Hits(SearchMode.Combined, 0, details: true)).Single(h => h.TmdbId == 2);

        Assert.Null(b.MatchedExcerpt);
        Assert.Null(b.MatchedSection);
        Assert.Null(b.Overview);          // blank overview becomes null
        Assert.Empty(b.Genres!);
    }

    [DockerFact]
    public async Task Details_AreOffByDefault_AndSimilarityIsRawCosine()
    {
        var hits = await Hits(SearchMode.Combined, 0.04, pool: 3, limit: 3);
        Assert.All(hits, h => { Assert.Null(h.MatchedExcerpt); Assert.Null(h.Genres); });

        var b = hits.Single(h => h.TmdbId == 2);
        Assert.Equal(Math.Cos(15 * Math.PI / 180), b.Similarity, 3);   // not boosted
        Assert.True(b.Score > b.Similarity);
    }

    [DockerFact]
    public async Task Details_EmptyPosterPath_IsReturnedAsNull()
    {
        var hits = await Hits(SearchMode.Combined, 0, details: true);

        Assert.Null(hits.Single(h => h.TmdbId == 1).PosterPath);       // "" in the DB
        Assert.Equal("/d.jpg", hits.Single(h => h.TmdbId == 4).PosterPath);
    }
}