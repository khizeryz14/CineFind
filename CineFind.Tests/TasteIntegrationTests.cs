using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector;

namespace CineFind.Tests;

// Rows use their own model tag, so they never mix with other tests' data.
// vector(angle) = (cos, sin, 0, ...). Seeds A (0 deg) and B (20 deg) average to a 10 deg centroid.
//  9001 A         0   seed, franchise 500
//  9002 B        20   seed, no franchise
//  9010 Sequel    5   franchise 500 (A's franchise)  -> 5 deg from centroid, votes 1,000
//  9011 Near     12   no franchise, votes 10         -> 2 deg
//  9012 Mid      40   franchise not fetched, 100k    -> 30 deg
//  9013 Far      80   votes 5M (popularity bait)     -> 70 deg
//  9014 other model at 11   (invisible, invalid seed)
//  9015 no film vector      (invisible, invalid seed)
//  9016 Opposite 180        (cancels A out)
public class TasteIntegrationTests(PgFixture pg) : IClassFixture<PgFixture>, IAsyncLifetime
{
    private const string Model = "taste-test";

    private static Vector Vec(double deg)
    {
        var v = new float[768];
        v[0] = (float)Math.Cos(deg * Math.PI / 180);
        v[1] = (float)Math.Sin(deg * Math.PI / 180);
        return new Vector(v);
    }

    private static Film F(int id, double? deg, int votes, int? franchise, string model = Model,
        string[]? genres = null, string[]? directors = null) => new()
    {
        TmdbId = id, Title = $"Film {id}", Year = 2000, VoteCount = votes,
        FranchiseId = franchise,
        Genres = genres ?? [], Directors = directors ?? [],
        EmbeddingModel = model,
        Embedding = deg is null ? null : Vec(deg.Value),
        FetchedAtUtc = DateTime.UtcNow
    };

    public async Task InitializeAsync()
    {
        await using var db = pg.NewDb();
        if (await db.Films.AnyAsync(f => f.TmdbId == 9001)) return;   // seed once per container

        db.Films.AddRange(
            F(9001, 0, 100, 500, genres: ["Drama", "Crime"], directors: ["Dir A"]),
            F(9002, 20, 100, 0, genres: ["Drama"], directors: ["Dir X"]),
            F(9010, 5, 1_000, 500),
            F(9011, 12, 10, 0, genres: ["Drama", "Comedy"], directors: ["Dir X"]),
            F(9012, 40, 100_000, null),
            F(9013, 80, 5_000_000, 0),
            F(9014, 11, 100, 0, model: "other"),
            F(9015, null, 100, 0),
            F(9016, 180, 1, 0));
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<TasteResult> Run(
        int[] seeds, bool excludeFranchise = true, int pool = 50, int limit = 50,
        double w = 0, string model = Model, TasteAggregation agg = TasteAggregation.Centroid)
    {
        await using var db = pg.NewDb();
        var svc = new TasteService(
            db,
            Options.Create(new TasteOptions { PoolSize = pool, PopularityWeight = w, Aggregation = agg }),
            Options.Create(new AiOptions { EmbeddingModel = model }));
        return await svc.RecommendAsync(seeds, limit, excludeFranchise, CancellationToken.None);
    }
    private static int[] Ids(TasteResult r) => r.Hits.Select(h => h.TmdbId).ToArray();

    [DockerFact]
    public async Task ExcludesSeeds_AndTheirFranchise()
    {
        // Sequel (9010) shares A's franchise: gone. Mid has no fetched franchise: stays.
        Assert.Equal(new[] { 9011, 9012, 9013 }, Ids(await Run([9001, 9002], limit: 3)));
    }

    [DockerFact]
    public async Task FranchiseExclusion_CanBeTurnedOff()
    {
        Assert.Equal(new[] { 9011, 9010, 9012, 9013 },
            Ids(await Run([9001, 9002], excludeFranchise: false, limit: 4)));
    }

    [DockerFact]
    public async Task SeedsAreExcluded_EvenWithoutFranchiseExclusion()
    {
        var ids = Ids(await Run([9001, 9002], excludeFranchise: false));

        Assert.DoesNotContain(9001, ids);
        Assert.DoesNotContain(9002, ids);
    }

    [DockerTheory]
    [InlineData(0.0)]
    [InlineData(0.04)]
    [InlineData(10.0)]
    public async Task Pool_IsFixedBeforePopularity(double w)
    {
        // Pool of 2 = Near and Mid by distance. Far (5M votes) must stay out even at an absurd weight.
        var ids = Ids(await Run([9001, 9002], pool: 2, limit: 2, w: w));

        Assert.Equal(new[] { 9011, 9012 }, ids.Order());
    }

    [DockerFact]
    public async Task Rerank_ReordersWithinPool_ByPopularity()
    {
        Assert.Equal(new[] { 9011, 9012 }, Ids(await Run([9001, 9002], pool: 2, limit: 2, w: 0.0)));
        Assert.Equal(new[] { 9012, 9011 }, Ids(await Run([9001, 9002], pool: 2, limit: 2, w: 0.04)));
    }

    [DockerFact]
    public async Task UnknownUnembeddedAndOtherModelSeeds_AreRejected()
    {
        var r = await Run([9001, 9014, 9015, 424242]);

        Assert.Equal(new[] { 9014, 9015, 424242 }, r.RejectedSeeds.Order());
        Assert.Empty(r.Hits);
        Assert.False(r.SeedsCancelOut);
    }

    [DockerFact]
    public async Task Search_ScansOnlyConfiguredModel()
    {
        var r = await Run([9001], model: "other");   // only 9014 exists on that model

        Assert.Equal(new[] { 9001 }, r.RejectedSeeds);
        Assert.Empty(r.Hits);
    }

    [DockerFact]
    public async Task SeedsThatCancelOut_ReturnFlag_NotResults()
    {
        var r = await Run([9001, 9016]);

        Assert.True(r.SeedsCancelOut);
        Assert.Empty(r.Hits);
        Assert.Empty(r.RejectedSeeds);
    }

    [DockerFact]
    public async Task Explanation_NamesNearestSeed_AndSharedTags()
    {
        var near = (await Run([9001, 9002], limit: 3)).Hits.Single(h => h.TmdbId == 9011);

        Assert.Equal(9002, near.BecauseTmdbId);              // 8 deg from B, 12 deg from A
        Assert.Equal("Film 9002", near.BecauseTitle);
        Assert.Equal(new[] { "Drama" }, near.SharedGenres);
        Assert.Equal(new[] { "Dir X" }, near.SharedDirectors);
        Assert.Equal(Math.Cos(2 * Math.PI / 180), near.Similarity, 3);   // raw cosine to the 10 deg centroid
    }

    [DockerFact]
    public async Task MaxSim_UsesNearestSeed_NotTheCentroid()
    {
        Assert.Equal(new[] { 9010, 9011, 9012, 9013 },
            Ids(await Run([9001, 9002], excludeFranchise: false, limit: 4, agg: TasteAggregation.MaxSim)));
        Assert.Equal(new[] { 9011, 9010, 9012, 9013 },
            Ids(await Run([9001, 9002], excludeFranchise: false, limit: 4)));   // centroid, for contrast
    }
}