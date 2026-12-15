using System.Net;
using CineFind.Core.Search;

namespace CineFind.Tests;

public sealed class FakeTaste : ITasteService
{
    public int Calls { get; private set; }
    public IReadOnlyList<int> LastIds { get; private set; } = [];
    public int LastLimit { get; private set; }
    public bool LastExcludeFranchise { get; private set; }
    public TasteResult Result { get; set; } = new([], [], false);

    public Task<TasteResult> RecommendAsync(
        IReadOnlyList<int> seedTmdbIds, int limit, bool excludeFranchise, CancellationToken ct)
    {
        Calls++;
        LastIds = seedTmdbIds;
        LastLimit = limit;
        LastExcludeFranchise = excludeFranchise;
        return Task.FromResult(Result);
    }

    public void Reset()
    {
        Calls = 0; LastIds = []; LastLimit = 0; LastExcludeFranchise = false;
        Result = new([], [], false);
    }
}

public class TasteApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public TasteApiTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Taste.Reset();
        _client = factory.CreateClient();
    }

    [Theory]
    [InlineData("")]                               // no ids
    [InlineData("?ids=1&ids=2&ids=3&ids=4&ids=5")] // more than MaxSeeds (4)
    public async Task WrongSeedCount_Returns400_AndDoesNotCallService(string qs)
    {
        var res = await _client.GetAsync("/api/taste" + qs);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, _factory.Taste.Calls);
    }

    [Fact]
    public async Task NonNumericId_Returns400()
    {
        var res = await _client.GetAsync("/api/taste?ids=abc");

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, _factory.Taste.Calls);
    }

    [Fact]
    public async Task DuplicateIds_AreCollapsed()
    {
        var res = await _client.GetAsync("/api/taste?ids=7&ids=7&ids=9");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(new[] { 7, 9 }, _factory.Taste.LastIds);
    }

    [Fact]
    public async Task FourSeeds_AreAccepted()
    {
        var res = await _client.GetAsync("/api/taste?ids=1&ids=2&ids=3&ids=4");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(4, _factory.Taste.LastIds.Count);
    }

    [Theory]
    [InlineData(null, 10)]   // default
    [InlineData("0", 1)]
    [InlineData("20", 20)]
    [InlineData("99", 20)]
    public async Task Limit_IsClamped(string? limit, int expected)
    {
        var res = await _client.GetAsync("/api/taste?ids=1" + (limit is null ? "" : $"&limit={limit}"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(expected, _factory.Taste.LastLimit);
    }

    [Theory]
    [InlineData(null, true)]   // default: franchise exclusion on
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task ExcludeFranchise_DefaultsToTrue(string? flag, bool expected)
    {
        await _client.GetAsync("/api/taste?ids=1" + (flag is null ? "" : $"&excludeFranchise={flag}"));

        Assert.Equal(expected, _factory.Taste.LastExcludeFranchise);
    }

    [Fact]
    public async Task RejectedSeeds_Return400_NamingTheIds()
    {
        _factory.Taste.Result = new([], [424242], false);

        var res = await _client.GetAsync("/api/taste?ids=424242");

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("424242", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SeedsThatCancelOut_Return422()
    {
        _factory.Taste.Result = new([], [], true);

        var res = await _client.GetAsync("/api/taste?ids=1&ids=2");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    [Fact]
    public async Task Success_JsonContract_IsCamelCase()
    {
        _factory.Taste.Result = new(
            [new TasteHit(11, "Near", 2001, 1.04, 0.99, ["Drama"], ["Dir X"], "/p.jpg", "Ov", "Near (film)",
                2, "Seed B", ["Drama"], ["Dir X"], [])],
            [], false);

        var json = await (await _client.GetAsync("/api/taste?ids=2")).Content.ReadAsStringAsync();

        Assert.Contains("\"tmdbId\":11", json);
        Assert.Contains("\"similarity\":0.99", json);
        Assert.Contains("\"becauseTmdbId\":2", json);
        Assert.Contains("\"becauseTitle\":\"Seed B\"", json);
        Assert.Contains("\"sharedGenres\":[\"Drama\"]", json);
        Assert.Contains("\"sharedDirectors\":[\"Dir X\"]", json);
        Assert.Contains("\"posterPath\":\"/p.jpg\"", json);
    }

    [Fact]
    public async Task NoHits_Returns200_WithEmptyArray()
    {
        var res = await _client.GetAsync("/api/taste?ids=1");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("[]", await res.Content.ReadAsStringAsync());
    }
}