using System.Collections.Concurrent;
using System.Net;
using CineFind.Api;
using CineFind.Core.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CineFind.Tests;

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Capture(Messages);
    public void Dispose() { }

    private sealed class Capture(ConcurrentQueue<string> q) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => q.Enqueue(formatter(state, exception));
    }
}

public sealed class TestFactory(IDictionary<string, string?>? config = null, Action<IServiceCollection>? services = null)
    : WebApplicationFactory<Program>
{
    public FakeSearch Search { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (config is not null)
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));

        builder.ConfigureLogging(l => l.AddProvider(Logs));

        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IFilmSearchService>();
            s.AddSingleton<IFilmSearchService>(Search);
            s.Configure<RateLimitSettings>(o => o.PermitLimit = 10_000);
            services?.Invoke(s);
        });
    }
}

public class ApiHardeningTests
{
    private static string Url(string q) => $"/api/search?q={Uri.EscapeDataString(q)}";

    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        using var f = new TestFactory();
        var res = await f.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Healthy", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnhandledException_Returns500ProblemDetails_WithoutLeakingMessage()
    {
        using var f = new TestFactory();
        f.Search.Throw = new InvalidOperationException("boom-secret-detail");

        var res = await f.CreateClient().GetAsync(Url("q"));
        var body = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"status\":500", body);
        Assert.DoesNotContain("boom-secret-detail", body);
    }

    [Fact]
    public async Task BackingServiceFailure_Returns503()
    {
        using var f = new TestFactory();
        f.Search.Throw = new HttpRequestException("ollama down");

        var res = await f.CreateClient().GetAsync(Url("q"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task MissingQ_ReturnsValidationProblemDetails()
    {
        using var f = new TestFactory();
        var res = await f.CreateClient().GetAsync("/api/search");
        var body = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"errors\"", body);
        Assert.Contains("\"q\"", body);
    }

    [Theory]
    [InlineData(500, HttpStatusCode.OK)]
    [InlineData(501, HttpStatusCode.BadRequest)]
    public async Task QueryLength_IsCapped(int length, HttpStatusCode expected)
    {
        using var f = new TestFactory();
        var res = await f.CreateClient().GetAsync(Url(new string('a', length)));

        Assert.Equal(expected, res.StatusCode);
        Assert.Equal(expected == HttpStatusCode.OK ? 1 : 0, f.Search.Calls);
    }

    [Fact]
    public async Task RateLimit_Returns429WithRetryAfter_AndSparesHealth()
    {
        using var f = new TestFactory(services: s =>
            s.Configure<RateLimitSettings>(o => { o.PermitLimit = 2; o.WindowSeconds = 60; }));
        var c = f.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url("a"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url("a"))).StatusCode);

        var third = await c.GetAsync(Url("a"));

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.True(third.Headers.Contains("Retry-After"));
        Assert.Equal("application/problem+json", third.Content.Headers.ContentType?.MediaType);
        Assert.Equal(2, f.Search.Calls);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health")).StatusCode);
    }

    [Theory]
    [InlineData("https://app.test", true)]
    [InlineData("https://evil.test", false)]
    public async Task Cors_AllowsOnlyConfiguredOrigins(string origin, bool allowed)
    {
        using var f = new TestFactory(new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "https://app.test" });
        var req = new HttpRequestMessage(HttpMethod.Get, Url("q"));
        req.Headers.Add("Origin", origin);

        var res = await f.CreateClient().SendAsync(req);

        Assert.Equal(allowed, res.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cors_WithNoConfiguredOrigins_AddsNoHeaders()
    {
        using var f = new TestFactory();
        var req = new HttpRequestMessage(HttpMethod.Get, Url("q"));
        req.Headers.Add("Origin", "https://app.test");

        var res = await f.CreateClient().SendAsync(req);

        Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Logs_HaveCountsAndLatency_ButNeverQueryText()
    {
        using var f = new TestFactory();
        f.Search.Result = [new SearchHit(1, "A", 2000, 1.0)];
        const string secret = "zebra-quantum-heist plot";

        var res = await f.CreateClient().GetAsync(Url(secret));
        var all = f.Logs.Messages.ToArray();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(all, m => m.Contains("1 results") && m.Contains(" ms"));
        Assert.DoesNotContain(all, m => m.Contains("zebra"));
    }

    [Fact]
    public async Task Root_ServesFrontEnd()
    {
        using var f = new TestFactory();
        var res = await f.CreateClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("CineFind", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FrontEnd_CarriesRequiredAttribution()
    {
        using var f = new TestFactory();
        var html = await (await f.CreateClient().GetAsync("/")).Content.ReadAsStringAsync();

        Assert.Contains("not endorsed, certified, or otherwise approved by TMDB", html);
        Assert.Contains("https://www.themoviedb.org", html);
        Assert.Contains("CC BY-SA 4.0", html);
        Assert.Contains("tmdb-logo.svg", html);
    }
    
}