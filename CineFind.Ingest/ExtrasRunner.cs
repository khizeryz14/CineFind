using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace CineFind.Ingest;

public class ExtrasRunner(TmdbClient tmdb, IConfiguration config)
{
    private const int DelayMs = 100;
    private const int MaxRetries = 5;

    public async Task RunAsync(CancellationToken ct)
    {
        var counts = ParseCounts(config["Extras:Counts"] ?? "hi=500,ta=50,te=50,ml=50,kn=50");
        var listsDir = config["Extras:ListsDir"] ?? Path.Combine("..", "data", "lists");
        var outPath = config["Extras:Output"] ?? Path.Combine("..", "data", "extra-ids.json");
        var unresolvedPath = config["Extras:Unresolved"] ?? Path.Combine("..", "data", "extras-unresolved.txt");

        var entries = new HashSet<(int Id, string Source)>();
        var unresolved = new List<string>();

        // 1. Language top lists
        foreach (var (lang, perLang) in counts)
        {
            int got = 0;
            for (int page = 1; got < perLang && page <= 500; page++)
            {
                var res = await RetryAsync(() => tmdb.DiscoverByLanguageAsync(lang, page, ct), ct);
                foreach (var m in res.Results)
                {
                    if (got >= perLang) break;
                    entries.Add((m.Id, $"{lang}-top"));
                    got++;
                }
                if (page >= res.TotalPages) break;
                await Task.Delay(DelayMs, ct);
            }
            Console.WriteLine($"{lang}-top: {got} films");
        }

        // 2. Curated CSV lists (title,year[,imdbId])
        if (Directory.Exists(listsDir))
        {
            foreach (var file in Directory.GetFiles(listsDir, "*.csv").Order(StringComparer.Ordinal))
            {
                var source = Path.GetFileNameWithoutExtension(file);
                int ok = 0, bad = 0;

                foreach (var line in File.ReadAllLines(file))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
                    var cells = SplitCsv(line);
                    if (cells[0].Equals("title", StringComparison.OrdinalIgnoreCase)) continue;

                    var title = cells[0];
                    int? year = cells.Count > 1 && int.TryParse(cells[1], out var y) ? y : null;
                    var imdb = cells.Count > 2 && cells[2].Length > 0 ? cells[2] : null;

                    int? forcedId = cells.Count > 3 && int.TryParse(cells[3], out var tid) ? tid : null;
                    if (forcedId is { } fid) { entries.Add((fid, source)); ok++; continue; }

                    (int? Id, string Note) r;
                    try { r = await ResolveAsync(title, year, imdb, ct); }
                    catch (HttpRequestException ex) { r = (null, $"HTTP error: {ex.Message}"); }

                    if (r.Id is { } id) { entries.Add((id, source)); ok++; }
                    else { unresolved.Add($"{source} | {title} | {year} | {r.Note}"); bad++; }

                    await Task.Delay(DelayMs, ct);
                }
                Console.WriteLine($"{source}: {ok} resolved, {bad} unresolved");
            }
        }
        else Console.WriteLine($"No lists directory at {listsDir}; language lists only.");

        // 3. Write outputs
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        var json = entries
            .OrderBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.Id)
            .Select(e => new { tmdbId = e.Id, source = e.Source });
        await File.WriteAllTextAsync(outPath,
            JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }), ct);
        await File.WriteAllLinesAsync(unresolvedPath, unresolved, ct);

        Console.WriteLine($"\nWrote {entries.Count} entries ({entries.Select(e => e.Id).Distinct().Count()} unique films) to {outPath}");
        Console.WriteLine($"Unresolved: {unresolved.Count} (see {unresolvedPath})");
    }

    private async Task<(int? Id, string Note)> ResolveAsync(string title, int? year, string? imdb, CancellationToken ct)
    {
        if (imdb is not null)
        {
            var found = await RetryAsync(() => tmdb.FindByImdbAsync(imdb, ct), ct);
            if (found.MovieResults.Count > 0) return (found.MovieResults[0].Id, "");
            // not found by IMDb id: fall through to title search
        }

        var s = await RetryAsync(() => tmdb.SearchMovieAsync(title, ct), ct);
        var near = s.Results
            .Where(r => year is null || (YearOf(r.ReleaseDate) is { } ry && Math.Abs(ry - year.Value) <= 1))
            .ToList();

        var t = Norm(title);
        var exact = near.Where(r => Norm(r.Title) == t || Norm(r.OriginalTitle) == t).ToList();
        if (exact.Count > 0)
            return (exact.OrderByDescending(r => r.VoteCount).First().Id, "");

        var hints = string.Join("; ", s.Results.Take(3).Select(r => $"{r.Id} {r.Title} ({YearOf(r.ReleaseDate)})"));
        return (null, (near.Count == 0 ? "no year match" : "title mismatch") + $" | candidates: {hints}");
    }

    private static int? YearOf(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

    // lowercase, strip diacritics/punctuation/spaces
    private static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        return new string(s.Normalize(NormalizationForm.FormD)
            .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    private static List<string> SplitCsv(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (var c in line)
        {
            if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { cells.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private static async Task<T> RetryAsync<T>(Func<Task<T>> op, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return await op(); }
            catch (HttpRequestException ex) when (attempt < MaxRetries &&
                (ex.StatusCode == HttpStatusCode.TooManyRequests || (int?)ex.StatusCode >= 500))
            {
                int delay = (int)Math.Pow(2, attempt);
                Console.WriteLine($"TMDb returned {(int?)ex.StatusCode}. Retrying in {delay}s ({attempt}/{MaxRetries - 1})...");
                await Task.Delay(TimeSpan.FromSeconds(delay), ct);
            }
        }
    }

    private static List<(string Lang, int Count)> ParseCounts(string s) =>
    s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
     .Select(p => p.Split('='))
     .Select(a => (a[0].Trim(), int.Parse(a[1])))
     .ToList();
}