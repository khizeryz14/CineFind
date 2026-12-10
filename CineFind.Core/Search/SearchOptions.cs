namespace CineFind.Core.Search;

public enum SearchMode { FilmOnly, ChunksOnly, Combined }

public class SearchOptions
{
    public double PopularityWeight { get; set; } = 0.04;
    public SearchMode Mode { get; set; } = SearchMode.Combined;
    public int PoolSize { get; set; } = 50;
    public string[] ChunkSections { get; set; } = ["Lead", "Plot"];
    public bool IncludeDetails { get; set; } = false;   // API turns it on; Eval leaves it off
}