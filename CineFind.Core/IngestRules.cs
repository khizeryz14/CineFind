namespace CineFind.Core;

public static class IngestRules
{
    /// Fetch loop: skip TMDB call when the row is embedded, fresh and on the current model.
    public static bool CanSkipFetch(bool hasEmbedding, DateTime fetchedAtUtc, DateTime refreshCutoffUtc,
                                    string? storedModel, string currentModel) =>
        hasEmbedding && fetchedAtUtc >= refreshCutoffUtc && storedModel == currentModel;

    /// Used by both the rebuild pass and the fetch loop.
    public static bool NeedsEmbedding(string documentText, string? oldHash, string newHash,
                                      bool hadEmbedding, string? oldModel, string currentModel) =>
        !string.IsNullOrWhiteSpace(documentText) &&
        (!hadEmbedding || oldHash != newHash || oldModel != currentModel);
}