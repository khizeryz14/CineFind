using Pgvector;

namespace CineFind.Core;

public class Film
{
    public int Id { get; set; }
    public int TmdbId { get; set; }
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string OriginalLanguage { get; set; } = "";
    public double VoteAverage { get; set; }
    public int VoteCount { get; set; }
    public string? Tagline { get; set; }
    public string Overview { get; set; } = "";
    public string[] Genres { get; set; } = [];
    public string[] Keywords { get; set; } = [];
    public string OriginalTitle { get; set; } = "";
    public string[] Directors { get; set; } = [];
    public string[] LeadCast { get; set; } = [];
    public string? WikidataId { get; set; }
    public int? FranchiseId { get; set; }      // TMDB collection id; null = not fetched, 0 = TMDB lists none
    public string? FranchiseName { get; set; }
    public string? PosterPath { get; set; }   // TMDB poster path, e.g. "/abc.jpg"; null = none or not fetched yet
    public string DocumentText { get; set; } = "";   // exactly what was embedded
    public string DocumentHash { get; set; } = "";   // skip re-embedding unchanged text
    public string EmbeddingModel { get; set; } = ""; // vectors from different models aren't comparable
    public Vector? Embedding { get; set; }
    public string? WikipediaTitle { get; set; }
    public DateTime? WikipediaFetchedAtUtc { get; set; }
    public List<FilmChunk> Chunks { get; set; } = [];
    public string[] Collections { get; set; } = [];   // curated-list tags (e.g. "hi-top", "afi100")
    public DateTime FetchedAtUtc { get; set; }       // for TMDB's refresh requirement
    
}