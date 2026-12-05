using CineFind.Core.Wiki;

namespace CineFind.Tests;

public class ChunkerTests
{
    private static string Sentence(int i) => $"Item{i} is a short test sentence with exactly ten words.";
    private static string Text(int count) => string.Join(" ", Enumerable.Range(1, count).Select(Sentence));

    [Fact]
    public void Split_EmptyText_ReturnsNoChunks() =>
        Assert.Empty(Chunker.Split("   \n  "));

    [Fact]
    public void Split_ShortText_ReturnsOneChunk() =>
        Assert.Single(Chunker.Split("One short sentence.", 100, 20));

    [Fact]
    public void Split_LongText_RespectsTargetAndOverlapsNeighbours()
    {
        var chunks = Chunker.Split(Text(40), targetWords: 100, overlapWords: 20);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(Chunker.CountWords(c) <= 100));

        for (int i = 0; i + 1 < chunks.Count; i++)
        {
            var tail = Chunker.SplitSentences(chunks[i]).TakeLast(2);
            var head = Chunker.SplitSentences(chunks[i + 1]).Take(2);
            Assert.Equal(tail, head);
        }
    }

    [Fact]
    public void Split_LongText_LosesNoSentence()
    {
        var chunks = Chunker.Split(Text(40), 100, 20);
        var seen = chunks.SelectMany(Chunker.SplitSentences).ToHashSet();
        Assert.All(Enumerable.Range(1, 40), i => Assert.Contains(Sentence(i), seen));
    }

    [Fact]
    public void Split_SentenceLongerThanTarget_StaysWhole()
    {
        var longSentence = string.Join(" ", Enumerable.Repeat("word", 30)) + ".";
        Assert.Equal(longSentence, Assert.Single(Chunker.Split(longSentence, 10, 5)));
    }

    [Fact]
    public void SplitSentences_DoesNotSplitAfterAbbreviations() =>
        Assert.Equal(
            ["Dr. Smith met Mr. Jones in the U.S. Army camp.", "They left."],
            Chunker.SplitSentences("Dr. Smith met Mr. Jones in the U.S. Army camp. They left."));

    [Fact]
    public void SplitSentences_TreatsNewlineAsBoundary() =>
        Assert.Equal(2, Chunker.SplitSentences("First line has no period\nSecond line here.").Count);

    [Fact]
    public void Split_OutputContainsNoCarriageReturns() =>
        Assert.All(Chunker.Split(Text(20).Replace(" Item", "\r\nItem"), 50, 10), c => Assert.DoesNotContain('\r', c));
}