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

        // Rerank the fixed pool (pure function; see Reranker).
        var hits = Reranker.Rerank(
            candidates.Select(x => new Candidate(x.TmdbId, x.Title, x.Year, x.VoteCount, x.FilmDistance, x.ChunkDistance)),
            opt.Mode, opt.PopularityWeight, limit);

        return opt.IncludeDetails && hits.Count > 0
            ? await AddDetailsAsync(hits, queryVector, model, sections, ct)
            : hits;
    }

    // Display data for the final hits only: metadata plus the best-matching Lead/Plot chunk.
    private async Task<IReadOnlyList<SearchHit>> AddDetailsAsync(
        List<SearchHit> hits, Vector queryVector, string model, string[] sections, CancellationToken ct)
    {
        var tmdbIds = hits.Select(h => h.TmdbId).ToList();

        var films = await db.Films.AsNoTracking()
            .Where(f => tmdbIds.Contains(f.TmdbId))
            .Select(f => new { f.Id, f.TmdbId, f.Genres, f.Directors, f.Overview, f.WikipediaTitle, f.PosterPath })
            .ToListAsync(ct);

        var filmIds = films.Select(f => f.Id).ToList();

        // Choose the best chunk per film by distance first, then load only those texts.
        var distances = await db.FilmChunks.AsNoTracking()
            .Where(c => filmIds.Contains(c.FilmId) && c.Embedding != null
                        && c.EmbeddingModel == model && sections.Contains(c.Section))
            .Select(c => new { c.Id, c.FilmId, D = c.Embedding!.CosineDistance(queryVector) })
            .ToListAsync(ct);

        var bestIds = distances.GroupBy(x => x.FilmId).Select(g => g.MinBy(x => x.D)!.Id).ToList();

        var best = await db.FilmChunks.AsNoTracking()
            .Where(c => bestIds.Contains(c.Id))
            .Select(c => new { c.FilmId, c.Section, c.Text })
            .ToDictionaryAsync(c => c.FilmId, ct);

        var byTmdb = films.ToDictionary(f => f.TmdbId);

        return hits.Select(h =>
        {
            if (!byTmdb.TryGetValue(h.TmdbId, out var f)) return h;
            best.TryGetValue(f.Id, out var chunk);
            return h with
            {
                Genres = f.Genres,
                Directors = f.Directors,
                PosterPath = string.IsNullOrEmpty(f.PosterPath) ? null : f.PosterPath,
                Overview = string.IsNullOrWhiteSpace(f.Overview) ? null : f.Overview,
                WikipediaTitle = f.WikipediaTitle,
                MatchedSection = chunk?.Section,
                MatchedExcerpt = chunk?.Text
            };
        }).ToList();
    }
}
