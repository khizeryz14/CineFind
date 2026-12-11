using System.Net;
using CineFind.Core;
using Microsoft.EntityFrameworkCore;

namespace CineFind.Ingest;

/// One-off backfill: the normal ingest skips fresh films, so existing rows never get a poster path otherwise.
public class PosterRunner(TmdbClient tmdb, CineFindDbContext db)
{
    private const int DelayMs = 100;
    private const int SaveEvery = 100;

    public async Task RunAsync(CancellationToken ct = default)
    {
        var films = await db.Films
            .Where(f => f.PosterPath == null)
            .OrderByDescending(f => f.VoteCount)
            .ToListAsync(ct);

        Console.WriteLine($"=== Poster backfill: {films.Count} films with no stored poster state ===");

        int withPoster = 0, none = 0, failed = 0, sinceSave = 0;

        try
        {
            foreach (var f in films)
            {
                ct.ThrowIfCancellationRequested();

                string? poster;
                try
                {
                    poster = (await IngestRunner.ExecuteWithRetryAsync(
                        () => tmdb.GetPosterAsync(f.TmdbId, ct), ct)).PosterPath;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    poster = null;   // gone from TMDB: record "no poster"
                }
                catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
                {
                    Console.WriteLine($"Failed TMDB id {f.TmdbId}: {ex.Message}");   // stays null, retried next run
                    failed++;
                    continue;
                }

                f.PosterPath = poster ?? "";
                if (poster is null) none++; else withPoster++;

                if (++sinceSave >= SaveEvery)
                {
                    await db.SaveChangesAsync(ct);
                    sinceSave = 0;
                    Console.WriteLine($"Progress: {withPoster} posters | {none} none | {failed} failed");
                }

                await Task.Delay(DelayMs, ct);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled. Saving what has been fetched so far...");
        }

        await db.SaveChangesAsync(CancellationToken.None);

        Console.WriteLine("\n=== Poster backfill finished ===");
        Console.WriteLine($"With poster: {withPoster}");
        Console.WriteLine($"No poster:   {none}");
        Console.WriteLine($"Failed (re-run): {failed}");
    }
}