using System.Net;
using System.Text.Json;
using CineFind.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CineFind.Ingest;

public class WikipediaRunner(WikipediaClient wiki, CineFindDbContext db, IConfiguration config)
{
    private const string WikipediaApi = "https://en.wikipedia.org/w/api.php";
    private const string WikidataApi = "https://www.wikidata.org/w/api.php";

    // ---- Mode: wiki-probe ------------------------------------------------------------
    public async Task ProbeAsync(int count, CancellationToken ct)
    {
        Console.WriteLine($"Token configured: {!string.IsNullOrEmpty(config["Wikimedia:AccessToken"])}");
        Console.WriteLine($"Contact configured: {config["Wikimedia:Contact"]}\n");

        // 1. Who does Wikimedia think we are, and which limits does it report?
        foreach (var api in new[] { WikipediaApi, WikidataApi })
        {
            Console.WriteLine(api);
            try
            {
                using var doc = JsonDocument.Parse(await wiki.GetUserInfoAsync(api, ct));
                var ui = doc.RootElement.GetProperty("query").GetProperty("userinfo");
                var name = ui.TryGetProperty("name", out var n) ? n.GetString() : "?";
                var anon = ui.TryGetProperty("anon", out _);
                var limits = ui.TryGetProperty("ratelimits", out var rl) ? rl.GetRawText() : "(none listed)";
                Console.WriteLine($"  identified as: {name} | anonymous: {anon}");
                Console.WriteLine($"  ratelimits: {Trunc(limits, 500)}");
            }
            catch (WikimediaRateLimitedException ex)
            {
                Console.WriteLine($"  429: {ex.Message}\n  body: {Trunc(ex.Body, 200)}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  error: {ex.Message}");
            }
        }

        // 2. Sequential article requests until we hit a limit or finish.
        string[] titles =
        [
            "Inception", "The Matrix", "Die Hard", "Star Wars (film)",
            "Psycho (1960 film)", "Toy Story", "Jaws (film)", "Parasite (2019 film)"
        ];

        Console.WriteLine($"\nSending up to {count} article requests, one at a time, 250 ms apart...");
        int ok = 0;
        long totalMs = 0;
        int? limitedAt = null;

        for (int i = 1; i <= count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var title = titles[(i - 1) % titles.Length];
            var url = $"{WikipediaApi}?action=query&prop=extracts&explaintext=1&exsectionformat=wiki&redirects=1&format=json&titles={Uri.EscapeDataString(title)}";
            var r = await wiki.ProbeAsync(url, ct);
            Console.WriteLine($"#{i,3} {(int)r.Status} {r.Status,-18} {r.Millis,5} ms  {r.Headers}");

            if (r.Status == HttpStatusCode.TooManyRequests) { limitedAt = i; break; }
            if ((int)r.Status >= 400) break;

            ok++;
            totalMs += r.Millis;
            await Task.Delay(250, ct);
        }

        Console.WriteLine("\n=== Probe summary ===");
        Console.WriteLine($"Successful requests: {ok}");
        Console.WriteLine($"Average latency: {(ok > 0 ? totalMs / ok : 0)} ms");
        Console.WriteLine(limitedAt is null
            ? "No 429 seen in this probe."
            : $"First 429 at request #{limitedAt}.");
        Console.WriteLine($"Total requests sent this run: {wiki.RequestCount}");
    }

    // ---- Mode: wiki-titles (stage 5a) --------------------------------------------------
    public async Task TitlesAsync(CancellationToken ct)
    {
        var pending = await db.Films.AsNoTracking()
            .Where(f => f.WikidataId != null && f.WikipediaTitle == null)
            .Select(f => new { f.Id, QId = f.WikidataId! })
            .ToListAsync(ct);

        Console.WriteLine($"{pending.Count} films need an English Wikipedia title.");

        int mapped = 0, noSitelink = 0;

        foreach (var batch in pending.Chunk(50))
        {
            ct.ThrowIfCancellationRequested();

            Dictionary<string, string> titles;
            try
            {
                titles = await wiki.GetEnwikiTitlesAsync(batch.Select(b => b.QId), ct);
            }
            catch (WikimediaRateLimitedException ex)
            {
                Console.WriteLine($"\nStopped: {ex.Message}\nRe-run later; finished batches are already saved.");
                break;
            }

            foreach (var b in batch)
            {
                if (titles.TryGetValue(b.QId, out var title))
                {
                    await db.Films.Where(f => f.Id == b.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.WikipediaTitle, title), ct);
                    mapped++;
                }
                else noSitelink++;
            }

            Console.WriteLine($"mapped {mapped} | no enwiki sitelink {noSitelink} | requests {wiki.RequestCount}");
            await Task.Delay(500, ct);
        }

        // Coverage report
        var total = await db.Films.CountAsync(ct);
        var withTitle = await db.Films.CountAsync(f => f.WikipediaTitle != null, ct);
        var noWikidata = await db.Films.CountAsync(f => f.WikidataId == null, ct);

        Console.WriteLine("\n=== Coverage ===");
        Console.WriteLine($"Films: {total} | with enwiki title: {withTitle} ({100.0 * withTitle / total:F1}%) | without WikidataId: {noWikidata}");

        var missing = await db.Films.AsNoTracking()
            .Where(f => f.WikipediaTitle == null)
            .OrderByDescending(f => f.VoteCount)
            .Take(25)
            .Select(f => f.Title + " (" + f.Year + ")")
            .ToListAsync(ct);
        if (missing.Count > 0)
            Console.WriteLine("Most-voted films still missing a title:\n  " + string.Join("\n  ", missing));
    }

    // ---- Mode: wiki-sample (stage 5b) --------------------------------------------------

    public async Task SampleAsync(CancellationToken ct)
    {
        var dir = config["Sample:Dir"] ?? Path.Combine("..", "eval", "wiki-samples");
        Directory.CreateDirectory(dir);

        string[] names = ["Die Hard", "Star Wars", "Casablanca", "The Matrix", "Toy Story", "Parasite",
                        "Psycho", "Arrival", "Anatomy of a Fall", "The Virgin Suicides", "Superman", "Whiplash"];

        var films = await db.Films.AsNoTracking()
            .Where(f => names.Contains(f.Title) && f.WikipediaTitle != null)
            .Select(f => new { f.Title, f.Year, f.WikipediaTitle })
            .ToListAsync(ct);

        var notFound = names.Except(films.Select(f => f.Title)).ToList();
        if (notFound.Count > 0) Console.WriteLine("Not in DB / no title: " + string.Join(", ", notFound));

        foreach (var f in films)
        {
            try
            {
                var text = await wiki.GetArticleTextAsync(f.WikipediaTitle!, ct) ?? "";
                var safe = string.Concat($"{f.Title}-{f.Year}".Select(c => char.IsLetterOrDigit(c) ? c : '_'));
                await File.WriteAllTextAsync(Path.Combine(dir, safe + ".txt"), text, ct);
                var lead = text.Split('\n')[0];
                Console.WriteLine($"{f.Title} ({f.Year}) -> {f.WikipediaTitle}: {text.Length} chars | {Trunc(lead, 140)}");
            }
            catch (WikimediaRateLimitedException ex) { Console.WriteLine(ex.Message); break; }
            await Task.Delay(500, ct);
        }
    }
    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}