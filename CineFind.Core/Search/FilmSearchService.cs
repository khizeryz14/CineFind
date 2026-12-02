
using CineFind.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace CineFind.Core.Search;

public class FilmSearchService(
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IOptions<SearchOptions> options)
    : IFilmSearchService
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        string query,
        int limit,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        limit = Math.Clamp(limit, 1, 50);

        string searchText = $"search_query: {query.Trim()}";

        var result = await embedder.GenerateAsync(
            [searchText],
            cancellationToken: ct);

        var queryVector = new Vector(result[0].Vector.ToArray());

        double weight = options.Value.PopularityWeight;

        // Retrieve the 50 closest semantic matches first.
        var candidates = await db.Films
            .AsNoTracking()
            .Where(f => f.Embedding != null)
            .Select(f => new
            {
                f.TmdbId,
                f.Title,
                f.Year,
                f.VoteCount,
                Distance = f.Embedding!.CosineDistance(queryVector)
            })
            .OrderBy(x => x.Distance)
            .Take(50)
            .ToListAsync(ct);

        // Rerank those candidates using semantic similarity + popularity.
        var hits = candidates
            .Select(x =>
            {
                double similarity = 1.0 - x.Distance;
                double popularity = Math.Log10(Math.Max(x.VoteCount, 1));

                double finalScore = similarity + weight * popularity;

                return new SearchHit(
                    x.TmdbId,
                    x.Title,
                    x.Year,
                    finalScore);
            })
            .OrderByDescending(x => x.Score)
            .Take(limit)
            .ToList();

        return hits;
    }
}
