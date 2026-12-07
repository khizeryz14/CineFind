namespace CineFind.Core;

public class AiOptions
{
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    public string EmbeddingModel { get; set; } = "embeddinggemma";
    public string DocumentPrefix { get; set; } = "title: none | text: ";
    public string QueryPrefix { get; set; } = "task: search result | query: ";
}