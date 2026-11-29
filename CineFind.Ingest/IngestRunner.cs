using CineFind.Core;
using Microsoft.Extensions.AI;

namespace CineFind.Ingest;

public class IngestRunner(
    TmdbClient tmdb,
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder)
{
    public async Task RunAsync()
    {
        // TODO (yours):
        // 1. Page through discover until you have TargetCount (5,000) candidate ids.
        // 2. For each id not already stored (or older than your refresh age): fetch details.
        //    Skip films with an empty overview. Be polite with TMDB: limit concurrency and retry on 429.
        // 3. Build the document text (template above), hash it, compare to the stored hash.
        // 4. Embed changed documents in batches and upsert Film rows (set EmbeddingModel and FetchedAtUtc).
        // Make it safe to stop and re-run at any point.
    }
}