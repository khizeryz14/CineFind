using System.Net;
using CineFind.Core;
using Microsoft.EntityFrameworkCore;

namespace CineFind.Ingest;

/// One-off backfill of TMDB collection (franchise) ids: the normal ingest skips fresh films,
/// so existing rows never get them otherwise.
/// FranchiseId: null = not fetched yet, 0 = TMDB lists no collection, >0 = collection id.
public class FranchiseRunner(TmdbClient tmdb, CineFindDbContext db)
{
    private const int DelayMs = 100;
    private const int SaveEvery = 100;

    public async Task RunAsync(CancellationToken ct = default)
    {
        var films = await db.Films
            .Where(f => f.FranchiseId == null)
            .OrderByDescending(f => f.VoteCount)
            .ToListAsync(ct);

        Console.WriteLine($"=== Franchise backfill: {films.Count} films not yet checked ===");

        int inFranchise = 0, none = 0, failed = 0, sinceSave = 0;

        try
        {
            foreach (var f in films)
            {
                ct.ThrowIfCancellationRequested();

                CollectionInfo? collection;
                try
                {
                    collection = (await IngestRunner.ExecuteWithRetryAsync(
                        () => tmdb.GetFranchiseAsync(f.TmdbId, ct), ct)).BelongsToCollection;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    collection = null;   // gone from TMDB: record "none"
                }
                catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
                {
                    Console.WriteLine($"Failed TMDB id {f.TmdbId}: {ex.Message}");   // stays null, retried next run
                    failed++;
                    continue;
                }

                f.FranchiseId = collection?.Id ?? 0;
                f.FranchiseName = collection?.Name;
                if (collection is null) none++; else inFranchise++;

                if (++sinceSave >= SaveEvery)
                {
                    await db.SaveChangesAsync(ct);
                    sinceSave = 0;
                    Console.WriteLine($"Progress: {inFranchise} in a franchise | {none} none | {failed} failed");
                }

                await Task.Delay(DelayMs, ct);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled. Saving what has been fetched so far...");
        }

        await db.SaveChangesAsync(CancellationToken.None);

        Console.WriteLine("\n=== Franchise backfill finished ===");
        Console.WriteLine($"In a franchise: {inFranchise}");
        Console.WriteLine($"None:           {none}");
        Console.WriteLine($"Failed (re-run): {failed}");
    }
}