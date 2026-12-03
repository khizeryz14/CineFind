using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace CineFind.Ingest;

public class WikimediaRateLimitedException(TimeSpan? retryAfter, string body)
    : Exception($"Wikimedia returned 429. Retry-After: {(retryAfter is null ? "not sent" : $"{retryAfter.Value.TotalSeconds:F0}s")}")
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public string Body { get; } = body;
}

public record ProbeResult(HttpStatusCode Status, long Millis, string Headers);

public class WikipediaClient(HttpClient http)
{
    public int RequestCount { get; private set; }

    public async Task<string> GetRawAsync(string url, CancellationToken ct)
    {
        RequestCount++;
        using var resp = await http.GetAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            throw new WikimediaRateLimitedException(RetryAfterOf(resp), await resp.Content.ReadAsStringAsync(ct));
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    // For the probe: never throws on HTTP errors, reports status, latency and any limit/retry headers.
    public async Task<ProbeResult> ProbeAsync(string url, CancellationToken ct)
    {
        RequestCount++;
        var sw = Stopwatch.StartNew();
        using var resp = await http.GetAsync(url, ct);
        sw.Stop();
        var interesting = resp.Headers.Concat(resp.Content.Headers)
            .Where(h => h.Key.Contains("limit", StringComparison.OrdinalIgnoreCase) ||
                        h.Key.Contains("retry", StringComparison.OrdinalIgnoreCase))
            .Select(h => $"{h.Key}={string.Join(",", h.Value)}");
        return new ProbeResult(resp.StatusCode, sw.ElapsedMilliseconds, string.Join("; ", interesting));
    }

    public Task<string> GetUserInfoAsync(string apiBase, CancellationToken ct) =>
        GetRawAsync($"{apiBase}?action=query&meta=userinfo&uiprop=ratelimits&format=json", ct);

    // Wikidata ids -> English Wikipedia titles (up to 50 ids per call)
    public async Task<Dictionary<string, string>> GetEnwikiTitlesAsync(IEnumerable<string> qids, CancellationToken ct)
    {
        var url = "https://www.wikidata.org/w/api.php?action=wbgetentities" +
                  $"&ids={string.Join("|", qids)}&props=sitelinks&sitefilter=enwiki&format=json";
        using var doc = JsonDocument.Parse(await GetRawAsync(url, ct));
        var result = new Dictionary<string, string>();
        if (!doc.RootElement.TryGetProperty("entities", out var entities)) return result;

        foreach (var e in entities.EnumerateObject())
            if (e.Value.TryGetProperty("sitelinks", out var sl) &&
                sl.TryGetProperty("enwiki", out var en) &&
                en.TryGetProperty("title", out var t))
                result[e.Name] = t.GetString()!;
        return result;
    }

    // Full plain-text article with "== Heading ==" markers (one title per request)
    public async Task<string?> GetArticleTextAsync(string title, CancellationToken ct)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=query&prop=extracts&explaintext=1" +
                  $"&exsectionformat=wiki&redirects=1&format=json&titles={Uri.EscapeDataString(title)}";
        using var doc = JsonDocument.Parse(await GetRawAsync(url, ct));
        foreach (var page in doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject())
            return page.Value.TryGetProperty("extract", out var ex) ? ex.GetString() : null;
        return null;
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage r)
    {
        var ra = r.Headers.RetryAfter;
        if (ra?.Delta is { } delta) return delta;
        if (ra?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }
}