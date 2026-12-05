namespace CineFind.Core;

public class FilmArticle
{
    public int FilmId { get; set; }                 // primary key: one article per film
    public Film Film { get; set; } = null!;
    public string SourceTitle { get; set; } = "";   // for attribution
    public string Text { get; set; } = "";
    public DateTime FetchedAtUtc { get; set; }
}