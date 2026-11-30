namespace CineFind.Core.Search;

public record SearchHit(int TmdbId, string Title, int? Year, double Score);

public interface IFilmSearchService
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        throw new NotImplementedException();
    }
}