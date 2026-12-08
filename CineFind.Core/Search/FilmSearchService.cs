using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace CineFind.Core.Search;

public class FilmSearchService(
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IOptions<SearchOptions> options,
    IOptions<AiOptions> ai)
    : IFilmSearchService
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var opt = options.Value;
        limit = Math.Clamp(limit, 1, 50);
        int pool = Math.Max(opt.PoolSize, limit);
        var sections = opt.ChunkSections;

        var result = await embedder.GenerateAsync([ai.Value.QueryPrefix + query.Trim()], cancellationToken: ct);
        var queryVector = new Vector(result[0].Vector.ToArray());

        // Both distances per film, computed in one exact query.
        var model = ai.Value.EmbeddingModel;

        var scored = db.Films.AsNoTracking()
            .Where(f => f.Embedding != null && f.EmbeddingModel == model)
            .Select(f => new
            {
                f.TmdbId, f.Title, f.Year, f.VoteCount,
                FilmDistance = f.Embedding!.CosineDistance(queryVector),
                ChunkDistance = f.Chunks
                    .Where(c => c.Embedding != null && c.EmbeddingModel == model && sections.Contains(c.Section))
                    .Min(c => (double?)c.Embedding!.CosineDistance(queryVector))
            });

        // Choose the 50-film pool by distance only; popularity never decides who enters the pool.
        var ordered = opt.Mode switch
        {
            SearchMode.FilmOnly => scored.OrderBy(x => x.FilmDistance),
            SearchMode.ChunksOnly => scored.Where(x => x.ChunkDistance != null).OrderBy(x => x.ChunkDistance),
            _ => scored.OrderBy(x => Math.Min(x.FilmDistance, x.ChunkDistance ?? x.FilmDistance))
        };

        var candidates = await ordered.Take(pool).ToListAsync(ct);

        // Rerank the fixed pool: similarity + weight * log10(votes).
        return candidates
            .Select(x =>
            {
                double distance = opt.Mode switch
                {
                    SearchMode.FilmOnly => x.FilmDistance,
                    SearchMode.ChunksOnly => x.ChunkDistance!.Value,
                    _ => Math.Min(x.FilmDistance, x.ChunkDistance ?? x.FilmDistance)
                };
                double score = (1.0 - distance) + opt.PopularityWeight * Math.Log10(Math.Max(x.VoteCount, 1));
                return new SearchHit(x.TmdbId, x.Title, x.Year, score);
            })
            .OrderByDescending(h => h.Score)
            .Take(limit)
            .ToList();
    }
}