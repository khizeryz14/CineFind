using CineFind.Core;

namespace CineFind.Tests;

public class IngestRulesTests
{
    private static readonly DateTime Cutoff = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private const string Model = "embeddinggemma";

    [Theory]
    [InlineData(true, 1, Model, true)]    // embedded, fresh, same model
    [InlineData(true, 0, Model, true)]    // exactly at cutoff counts as fresh
    [InlineData(true, -1, Model, false)]  // stale
    [InlineData(false, 1, Model, false)]  // no embedding
    [InlineData(true, 1, "nomic-embed-text", false)] // old model
    [InlineData(true, 1, null, false)]    // no model recorded
    public void CanSkipFetch(bool hasEmbedding, int daysAfterCutoff, string? storedModel, bool expected)
    {
        var fetched = Cutoff.AddDays(daysAfterCutoff);
        Assert.Equal(expected, IngestRules.CanSkipFetch(hasEmbedding, fetched, Cutoff, storedModel, Model));
    }

    [Theory]
    [InlineData("doc", "h1", "h1", true, Model, false)]   // unchanged
    [InlineData("doc", "h1", "h2", true, Model, true)]    // builder output changed
    [InlineData("doc", "h1", "h1", false, Model, true)]   // never embedded
    [InlineData("doc", "h1", "h1", true, "old", true)]    // model switched
    [InlineData("doc", "h1", "h1", true, null, true)]     // model missing
    [InlineData("doc", null, "h1", false, null, true)]    // brand-new film
    [InlineData("", "h1", "h2", false, Model, false)]     // nothing embeddable yet
    [InlineData("  ", null, "h", false, null, false)]
    public void NeedsEmbedding(string text, string? oldHash, string newHash, bool had, string? oldModel, bool expected)
    {
        Assert.Equal(expected, IngestRules.NeedsEmbedding(text, oldHash, newHash, had, oldModel, Model));
    }
}