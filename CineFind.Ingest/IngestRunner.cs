using CineFind.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Pgvector;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CineFind.Ingest;

public class IngestRunner(
    TmdbClient tmdb,
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IConfiguration config)
{
    private const int EmbeddingBatchSize = 32;
    private const int RefreshDays = 30;
    private const int MaxRetries = 5;
    private const int ExpectedDimensions = 768;
    private const int TmdbDelayMs = 100;

    private readonly int _targetCount = config.GetValue("Ingest:TargetCount", 5000);
    private readonly AiOptions _ai = config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
    private string _embeddingModel => _ai.EmbeddingModel;  // replaces the old config read

    public async Task RunAsync(CancellationToken ct = default)
    {
        Console.WriteLine($"=== CineFind Ingestion Started (target {_targetCount}, model {_embeddingModel}) ===");

        var refreshCutoff = DateTime.UtcNow.AddDays(-RefreshDays);

        // STEP 1: Discover candidate movie IDs.
        var movieIds = await DiscoverMovieIdsAsync(ct);
        Console.WriteLine($"Discovered {movieIds.Count} unique movies.");

        // STEP 2: Load existing records.
        var existingFilms = await db.Films
            .Where(f => movieIds.Contains(f.TmdbId))
            .ToDictionaryAsync(f => f.TmdbId, ct);
        Console.WriteLine($"Found {existingFilms.Count} existing database records.");


        // STEP 3: Process movies.
        var pending = new List<Film>();
        int processed = 0, skipped = 0, queued = 0, failed = 0, noOverview = 0;

        async Task FlushAsync(CancellationToken token)
        {
            if (pending.Count > 0)
            {
                Console.WriteLine($"Generating embeddings for {pending.Count} movies...");

                var generated = await embedder.GenerateAsync(
                    pending.Select(f => _ai.DocumentPrefix + f.DocumentText).ToArray(),
                    cancellationToken: token);

                if (generated.Count != pending.Count)
                    throw new InvalidOperationException("Embedding count does not match document count.");

                for (int i = 0; i < generated.Count; i++)
                {
                    var vector = generated[i].Vector.ToArray();
                    if (vector.Length != ExpectedDimensions)
                        throw new InvalidOperationException(
                            $"Expected {ExpectedDimensions} dimensions, received {vector.Length}.");

                    pending[i].Embedding = new Vector(vector);
                    pending[i].EmbeddingModel = _embeddingModel;
                }

                pending.Clear();
            }

            // Also persists metadata-only refreshes.
            await db.SaveChangesAsync(token);
        }
        
        // STEP 23b: rebuild documents from stored data (no TMDB calls).
        // Catches DocumentBuilder changes, which the freshness check below can't see.
        foreach (var film in existingFilms.Values)
        {
            var text = DocumentBuilder.Build(film);
            var hash = GenerateHash(text);

            if (hash == film.DocumentHash &&
                film.Embedding != null &&
                film.EmbeddingModel == _embeddingModel)
                continue;

            film.DocumentText = text;
            film.DocumentHash = hash;
            pending.Add(film);
            queued++;

            if (pending.Count >= EmbeddingBatchSize)
                await FlushAsync(ct);
        }
        await FlushAsync(ct);   // finish this pass completely before the fetch loop starts
        Console.WriteLine($"Rebuild pass done: {queued} documents re-embedded from stored data.");

        try
        {
            foreach (var id in movieIds)
            {
                ct.ThrowIfCancellationRequested();

                existingFilms.TryGetValue(id, out var existing);

                // Fresh, same model, embedded: nothing to do.
                if (existing is { Embedding: not null } &&
                    existing.FetchedAtUtc >= refreshCutoff &&
                    existing.EmbeddingModel == _embeddingModel)
                {
                    skipped++;
                    continue;
                }

                MovieDetails details;
                try
                {
                    details = await ExecuteWithRetryAsync(() => tmdb.GetMovieAsync(id, ct), ct);
                }
                catch (Exception ex) when (
                    !ct.IsCancellationRequested &&
                    (ex is HttpRequestException || ex is TaskCanceledException))
                {
                    Console.WriteLine($"Failed to fetch TMDb ID {id}: {ex.Message}");
                    failed++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(details.Overview))
                {
                    noOverview++;
                    continue;
                }

                // Capture before overwriting, to decide whether re-embedding is needed.
                string? oldHash = existing?.DocumentHash;
                bool hadEmbedding = existing?.Embedding != null;
                string? oldModel = existing?.EmbeddingModel;

                var film = existing ?? new Film();
                ApplyMovieDetails(film, details);

                film.DocumentText = DocumentBuilder.Build(film);
                film.DocumentHash = GenerateHash(film.DocumentText);

                if (existing == null)
                {
                    db.Films.Add(film);
                    existingFilms[id] = film;
                }

                bool needsEmbedding =
                    !hadEmbedding ||
                    oldHash != film.DocumentHash ||
                    oldModel != _embeddingModel;

                if (needsEmbedding)
                {
                    pending.Add(film);
                    queued++;
                }

                processed++;

                if (pending.Count >= EmbeddingBatchSize)
                {
                    await FlushAsync(ct);
                    Console.WriteLine(
                        $"Progress: {processed} fetched | {skipped} skipped | {queued} embedded | {failed} failed");
                }

                await Task.Delay(TmdbDelayMs, ct);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled. Saving what has been fetched so far...");
        }

        // STEP 4: Flush the remainder (also runs after Ctrl+C).
        await FlushAsync(CancellationToken.None);

        Console.WriteLine("\n=== Ingestion Finished ===");
        Console.WriteLine($"Discovered:        {movieIds.Count}");
        Console.WriteLine($"Fetched:           {processed}");
        Console.WriteLine($"Skipped (fresh):   {skipped}");
        Console.WriteLine($"Embedded:          {queued}");
        Console.WriteLine($"No overview:       {noOverview}");
        Console.WriteLine($"Failed (re-run):   {failed}");
    }

    // DISCOVERY

    private async Task<List<int>> DiscoverMovieIdsAsync(CancellationToken ct)
    {
        var ids = new HashSet<int>();
        int page = 1, totalPages = 1;

        while (ids.Count < _targetCount && page <= totalPages)
        {
            var result = await ExecuteWithRetryAsync(() => tmdb.DiscoverAsync(page, ct), ct);

            totalPages = Math.Min(result.TotalPages, 500); // TMDB discover caps at 500 pages

            foreach (var movie in result.Results)
            {
                ids.Add(movie.Id);
                if (ids.Count >= _targetCount) break;
            }

            Console.WriteLine($"Discover page {page}/{totalPages}: {ids.Count}/{_targetCount}");
            page++;
        }

        return ids.ToList();
    }

    // ENTITY MAPPING (document and hash are set by the caller)

    private static void ApplyMovieDetails(Film film, MovieDetails d)
    {
        film.TmdbId = d.Id;
        film.Title = d.Title;
        film.OriginalTitle = d.OriginalTitle;
        film.OriginalLanguage = d.OriginalLanguage;
        film.Year = ExtractYear(d.ReleaseDate);
        film.RuntimeMinutes = d.Runtime;
        film.VoteAverage = d.VoteAverage;
        film.VoteCount = d.VoteCount;
        film.Tagline = d.Tagline;
        film.Overview = d.Overview!;

        film.Genres = d.Genres?.Select(g => g.Name).Distinct().ToArray() ?? [];
        film.Keywords = d.Keywords?.Keywords?.Select(k => k.Name).Distinct().ToArray() ?? [];
        film.Directors = d.Credits?.Crew?
            .Where(c => c.Job == "Director").Select(c => c.Name).Distinct().ToArray() ?? [];
        film.LeadCast = d.Credits?.Cast?
            .OrderBy(c => c.Order).Select(c => c.Name).Distinct().Take(8).ToArray() ?? [];

        film.WikidataId = d.ExternalIds?.WikidataId;
        film.FetchedAtUtc = DateTime.UtcNow;
    }

    private static int? ExtractYear(string? releaseDate) =>
        !string.IsNullOrWhiteSpace(releaseDate) &&
        releaseDate.Length >= 4 &&
        int.TryParse(releaseDate[..4], NumberStyles.None, CultureInfo.InvariantCulture, out int year)
            ? year
            : null;

    private static string GenerateHash(string document) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document)));

    // RETRY HANDLING

    private static async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (HttpRequestException ex) when (
                attempt < MaxRetries &&
                (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests ||
                 (int?)ex.StatusCode >= 500))
            {
                int delaySeconds = (int)Math.Pow(2, attempt);
                Console.WriteLine(
                    $"TMDb returned {(int?)ex.StatusCode}. Retrying in {delaySeconds}s ({attempt}/{MaxRetries - 1})...");
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct);
            }
        }
    }
}