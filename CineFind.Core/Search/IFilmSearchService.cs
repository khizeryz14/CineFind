namespace CineFind.Core.Search;

public record SearchHit(
    int TmdbId, string Title, int? Year, double Score,
    double Similarity = 0,
    string[]? Genres = null, string[]? Directors = null, string? Overview = null,
    string? WikipediaTitle = null, string? MatchedSection = null, string? MatchedExcerpt = null,  string? PosterPath = null);

public interface IFilmSearchService
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken ct);
}