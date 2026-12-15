using System.Net;
using System.Net.Http.Json;
using CineFind.Core.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CineFind.Tests;

public sealed class FakeSearch : IFilmSearchService
{
    public int Calls { get; private set; }
    public string? LastQuery { get; private set; }
    public int LastLimit { get; private set; }
    public IReadOnlyList<SearchHit> Result { get; set; } = [];
    public Exception? Throw { get; set; }

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        Calls++;
        if (Throw is not null) throw Throw;
        LastQuery = query;
        LastLimit = limit;
        return Task.FromResult(Result);
    }

    public void Reset() { Calls = 0; LastQuery = null; LastLimit = 0; Result = []; Throw = null;}
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public FakeSearch Search { get; } = new();
    public FakeTaste Taste { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IFilmSearchService>();
            s.AddSingleton<IFilmSearchService>(Search);
            s.RemoveAll<ITasteService>();
            s.AddSingleton<ITasteService>(Taste);
            s.Configure<CineFind.Api.RateLimitSettings>(o => o.PermitLimit = 10_000);
        });
}

public class SearchApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public SearchApiTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Search.Reset();
        _client = factory.CreateClient();
    }

    private static string Url(string q, string? limit = null) =>
        $"/api/search?q={Uri.EscapeDataString(q)}" + (limit is null ? "" : $"&limit={limit}");

    [Fact]
    public async Task MissingQ_Returns400_AndDoesNotCallService()
    {
        var res = await _client.GetAsync("/api/search");

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, _factory.Search.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyOrWhitespaceQ_Returns400_AndDoesNotCallService(string q)
    {
        var res = await _client.GetAsync(Url(q));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, _factory.Search.Calls);
    }

    [Fact]
    public async Task Query_IsTrimmedBeforeReachingService()
    {
        await _client.GetAsync(Url("  a thief enters dreams  "));

        Assert.Equal("a thief enters dreams", _factory.Search.LastQuery);
    }

    [Theory]
    [InlineData(null, 5)]     // default
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("1", 1)]
    [InlineData("20", 20)]
    [InlineData("21", 20)]
    [InlineData("1000", 20)]
    public async Task Limit_IsClamped(string? limit, int expected)
    {
        var res = await _client.GetAsync(Url("q", limit));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(expected, _factory.Search.LastLimit);
    }

    [Fact]
    public async Task NonNumericLimit_Returns400()
    {
        var res = await _client.GetAsync(Url("q", "abc"));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, _factory.Search.Calls);
    }

    [Fact]
    public async Task Success_ReturnsServiceResults_InOrder()
    {
        _factory.Search.Result =
        [
            new SearchHit(27205, "Inception", 2010, 1.04),
            new SearchHit(157336, "Interstellar", 2014, 0.98)
        ];

        var res = await _client.GetAsync(Url("dreams"));
        var hits = await res.Content.ReadFromJsonAsync<List<SearchHit>>();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(_factory.Search.Result, hits);
    }

    [Fact]
    public async Task Success_JsonContract_IsCamelCase()
    {
        _factory.Search.Result = [new SearchHit(27205, "Inception", 2010, 1.04)];

        var json = await (await _client.GetAsync(Url("dreams"))).Content.ReadAsStringAsync();

        Assert.Contains("\"tmdbId\":27205", json);
        Assert.Contains("\"title\":\"Inception\"", json);
        Assert.Contains("\"year\":2010", json);
        Assert.Contains("\"score\":", json);
    }

    [Fact]
    public async Task NoResults_Returns200_WithEmptyArray()
    {
        var res = await _client.GetAsync(Url("zzzz"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("[]", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task NullYear_IsSerialized()
    {
        _factory.Search.Result = [new SearchHit(1, "No Year", null, 0.5)];

        var hits = await (await _client.GetAsync(Url("q"))).Content.ReadFromJsonAsync<List<SearchHit>>();

        Assert.Null(hits![0].Year);
    }

    [Fact]
    public async Task Success_JsonContract_IncludesDetailFields()
    {
        _factory.Search.Result =
        [
            new SearchHit(1, "Inception", 2010, 1.04, 0.9, ["Drama"], ["Dir"], "Ov", "Inception", "Lead", "excerpt", "/p.jpg")
        ];

        var json = await (await _client.GetAsync(Url("q"))).Content.ReadAsStringAsync();

        Assert.Contains("\"similarity\":0.9", json);
        Assert.Contains("\"genres\":[\"Drama\"]", json);
        Assert.Contains("\"directors\":[\"Dir\"]", json);
        Assert.Contains("\"overview\":\"Ov\"", json);
        Assert.Contains("\"wikipediaTitle\":\"Inception\"", json);
        Assert.Contains("\"matchedSection\":\"Lead\"", json);
        Assert.Contains("\"matchedExcerpt\":\"excerpt\"", json);
        Assert.Contains("\"posterPath\":\"/p.jpg\"", json);
    }
}