using Pgvector;
namespace CineFind.Core;

public class FilmChunk
{
    public int Id { get; set; }
    public int FilmId { get; set; }
    public Film Film { get; set; } = null!;
    public string Section { get; set; } = "";     // "Plot", later "Production", "Reception"
    public int ChunkIndex { get; set; }
    public string Text { get; set; } = "";
    public string TextHash { get; set; } = "";
    public string EmbeddingModel { get; set; } = "";
    public Vector? Embedding { get; set; }
}