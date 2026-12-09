using CineFind.Core;

namespace CineFind.Tests;

public class GoldenSetTests
{
    private static GoldenItem G(string q = "a query", string e = "Film (2000)", string? t = "plot", string? s = null) =>
        new(q, e, t, s);

    // --- the real file ---

    [Fact]
    public void RealGoldenFile_IsValid()
    {
        var items = GoldenSet.Load(Path.Combine(AppContext.BaseDirectory, "golden.json"));

        Assert.NotEmpty(items);
        Assert.Empty(GoldenSet.Validate(items));
    }

    [Fact]
    public void RealGoldenFile_HasBothSplits()
    {
        var items = GoldenSet.Load(Path.Combine(AppContext.BaseDirectory, "golden.json"));

        Assert.Contains(items, g => string.Equals(g.Split, "test", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(items, g => g.Split is null || string.Equals(g.Split, "tune", StringComparison.OrdinalIgnoreCase));
    }

    // --- the validator itself ---

    [Fact]
    public void Validate_AcceptsGoodItems()
    {
        Assert.Empty(GoldenSet.Validate([G(), G("another", "WALL·E (2008)", "meta", "test")]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_FlagsEmptyQuery(string q)
    {
        Assert.Single(GoldenSet.Validate([G(q: q)]));
    }

    [Fact]
    public void Validate_FlagsDuplicateQuery_CaseAndWhitespaceInsensitive()
    {
        var p = GoldenSet.Validate([G("Same query"), G("  same QUERY ", "Other (1999)")]);
        Assert.Single(p);
        Assert.Contains("duplicate", p[0]);
    }

    [Theory]
    [InlineData("Inception")]
    [InlineData("Inception 2010")]
    [InlineData("Inception (10)")]
    [InlineData("")]
    public void Validate_FlagsBadLabelShape(string label)
    {
        Assert.Single(GoldenSet.Validate([G(e: label)]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Plot")]      // case matters: Eval filters on exact "meta"
    [InlineData("action")]
    public void Validate_FlagsBadType(string? type)
    {
        Assert.Single(GoldenSet.Validate([G(t: type)]));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("tune", 0)]
    [InlineData("TEST", 0)]
    [InlineData("dev", 1)]
    public void Validate_Split(string? split, int expectedProblems)
    {
        Assert.Equal(expectedProblems, GoldenSet.Validate([G(s: split)]).Count);
    }

    [Fact]
    public void Parse_ReadsFieldsCaseInsensitively_AndOptionalSplit()
    {
        var items = GoldenSet.Parse("""
            [ { "Query": "q1", "expected": "A (2001)", "type": "plot" },
              { "query": "q2", "expected": "B (2002)", "type": "meta", "split": "test" } ]
            """);

        Assert.Equal(2, items.Count);
        Assert.Null(items[0].Split);
        Assert.Equal("test", items[1].Split);
        Assert.Equal("B (2002)", items[1].Expected);
    }
}