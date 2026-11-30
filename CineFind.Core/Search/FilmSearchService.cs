
using CineFind.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace CineFind.Core.Search;

public class FilmSearchService(
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder)
    : IFilmSearchService
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        string query,
        int limit,
        CancellationToken ct)
    {
        // 1. Validate input.
        if (string.IsNullOrWhiteSpace(query))
            return [];

        limit = Math.Clamp(limit, 1, 100);

        // 2. Add the query prefix expected by the embedding model.
        string searchText = $"search_query: {query.Trim()}";

        // 3. Generate an embedding for the user's query.
        var result = await embedder.GenerateAsync(
            [searchText],
            cancellationToken: ct);

        float[] floats = result[0].Vector.ToArray();

        // 4. Convert the float array into a pgvector Vector.
        var queryVector = new Vector(floats);

        // 5. Find the nearest movie embeddings in PostgreSQL.
        var hits = await db.Films
            .AsNoTracking()
            .Where(f => f.Embedding != null)
            .Select(f => new
            {
                Film = f,
                Distance = f.Embedding!.CosineDistance(queryVector)
            })
            .OrderBy(x => x.Distance)
            .Take(limit)
            .Select(x => new SearchHit(
                x.Film.TmdbId,
                x.Film.Title,
                x.Film.Year,
                1.0 - x.Distance))
            .ToListAsync(ct);

        return hits;
    }
}
