using System.Net.Http.Json;
using System.Text.Json;

namespace CineFind.Ingest;

public class TmdbClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<DiscoverPage> DiscoverAsync(int page, CancellationToken ct = default) =>
        (await http.GetFromJsonAsync<DiscoverPage>(
            $"discover/movie?sort_by=vote_count.desc&include_adult=false&language=en-US&page={page}", Json, ct))!;

    public async Task<MovieDetails> GetMovieAsync(int tmdbId, CancellationToken ct = default) =>
        (await http.GetFromJsonAsync<MovieDetails>(
            $"movie/{tmdbId}?language=en-US&append_to_response=credits,keywords,external_ids", Json, ct))!;

    public async Task<PosterInfo> GetPosterAsync(int tmdbId, CancellationToken ct = default) =>
        (await http.GetFromJsonAsync<PosterInfo>($"movie/{tmdbId}?language=en-US", Json, ct))!;
        
    public async Task<DiscoverPage> DiscoverByLanguageAsync(string lang, int page, CancellationToken ct = default) =>
    (await http.GetFromJsonAsync<DiscoverPage>(
        $"discover/movie?sort_by=vote_count.desc&include_adult=false&language=en-US&with_original_language={lang}&page={page}", Json, ct))!;

    public async Task<FindResult> FindByImdbAsync(string imdbId, CancellationToken ct = default) =>
        (await http.GetFromJsonAsync<FindResult>(
            $"find/{Uri.EscapeDataString(imdbId)}?external_source=imdb_id&language=en-US", Json, ct))!;

    public async Task<SearchPage> SearchMovieAsync(string title, CancellationToken ct = default) =>
        (await http.GetFromJsonAsync<SearchPage>(
            $"search/movie?query={Uri.EscapeDataString(title)}&include_adult=false&language=en-US&page=1", Json, ct))!;        
    public async Task<FranchiseInfo> GetFranchiseAsync(int tmdbId, CancellationToken ct = default) =>
    (await http.GetFromJsonAsync<FranchiseInfo>($"movie/{tmdbId}?language=en-US", Json, ct))!;        
}

public record DiscoverPage(int Page, int TotalPages, List<DiscoverItem> Results);
public record DiscoverItem(int Id, string Title, int VoteCount);

public record MovieDetails(
    int Id, string Title, string OriginalTitle, string OriginalLanguage,
    string? ReleaseDate, int? Runtime, string? Tagline, string? Overview,
    double VoteAverage, int VoteCount,
    List<NamedItem> Genres, Credits Credits, KeywordsBlock Keywords, ExternalIds ExternalIds,
    string? PosterPath = null, CollectionInfo? BelongsToCollection = null);

public record NamedItem(int Id, string Name);
public record Credits(List<CastMember> Cast, List<CrewMember> Crew);
public record CastMember(string Name, int Order);
public record CrewMember(string Name, string Job);
public record PosterInfo(string? PosterPath);
public record KeywordsBlock(List<NamedItem> Keywords);
public record ExternalIds(string? ImdbId, string? WikidataId);
public record SearchItem(int Id, string Title, string? OriginalTitle, string? ReleaseDate, int VoteCount);
public record SearchPage(List<SearchItem> Results);
public record FindResult(List<SearchItem> MovieResults);
public record CollectionInfo(int Id, string Name);
public record FranchiseInfo(CollectionInfo? BelongsToCollection);