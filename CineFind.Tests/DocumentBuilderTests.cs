using CineFind.Core;

namespace CineFind.Tests;

public class DocumentBuilderTests
{
    private static Film Make(Action<Film>? tweak = null)
    {
        var f = new Film
        {
            Title = "Inception",
            Year = 2010,
            Overview = "A thief steals secrets through dreams.",
            Tagline = "Your mind is the scene of the crime.",
            Genres = ["Action", "Sci-Fi"],
            Directors = ["Christopher Nolan"],
            LeadCast = ["A", "B", "C", "D", "E", "F", "G"],
            Keywords = Enumerable.Range(1, 12).Select(i => $"k{i}").ToArray(),
            VoteAverage = 8.4
        };
        tweak?.Invoke(f);
        return f;
    }

    [Fact]
    public void Build_FullFilm_ProducesExactLayout_WithCaps()
    {
        var text = DocumentBuilder.Build(Make());

        var expected =
            "\"Your mind is the scene of the crime.\"\n" +
            "A thief steals secrets through dreams.\n" +
            "Genres: Action, Sci-Fi.\n" +
            "Directed by Christopher Nolan.\n" +
            "Starring A, B, C, D, E.\n" +                       // cast capped at 5
            "Themes: k1, k2, k3, k4, k5, k6, k7, k8, k9, k10.\n" + // keywords capped at 10
            "Widely regarded as a classic.\n";

        Assert.Equal(expected, text);
    }

    [Fact]
    public void Build_OmitsTitleAndYear()
    {
        var text = DocumentBuilder.Build(Make());
        Assert.DoesNotContain("Inception", text);
        Assert.DoesNotContain("2010", text);
    }

    [Fact]
    public void Build_SkipsEmptyParts()
    {
        var f = Make(x =>
        {
            x.Tagline = "";
            x.Genres = [];
            x.Directors = [];
            x.LeadCast = [];
            x.Keywords = [];
            x.VoteAverage = 6.0;
        });

        Assert.Equal("A thief steals secrets through dreams.\nMixed reception.\n", DocumentBuilder.Build(f));
    }

    [Theory]
    [InlineData(10.0, "Widely regarded as a classic.")]
    [InlineData(8.0, "Widely regarded as a classic.")]
    [InlineData(7.99, "Critically acclaimed.")]
    [InlineData(7.3, "Critically acclaimed.")]
    [InlineData(7.29, "Well received.")]
    [InlineData(6.5, "Well received.")]
    [InlineData(6.49, "Mixed reception.")]
    [InlineData(5.5, "Mixed reception.")]
    [InlineData(5.49, "Poorly received.")]
    [InlineData(0.0, "Poorly received.")]
    public void Build_ReceptionTiers_AtBoundaries(double vote, string phrase)
    {
        var text = DocumentBuilder.Build(Make(x => x.VoteAverage = vote));
        Assert.EndsWith(phrase + "\n", text);
    }

    [Fact]
    public void Build_NeverContainsCarriageReturn_AndTrimsOverview()
    {
        var f = Make(x => x.Overview = "  line1\r\nline2\rline3  ");
        var text = DocumentBuilder.Build(f);

        Assert.DoesNotContain('\r', text);
        Assert.Contains("line1\nline2\nline3\n", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_NoOverviewAndNoFallback_ReturnsEmpty(string? fallback)
    {
        var f = Make(x => x.Overview = "");
        Assert.Equal("", DocumentBuilder.Build(f, fallback));
    }

    [Fact]
    public void Build_BlankOverview_UsesFallback_AndNormalizesIt()
    {
        var f = Make(x => x.Overview = "  ");
        var text = DocumentBuilder.Build(f, "Lead one.\r\nLead two.");

        Assert.Contains("Lead one.\nLead two.\n", text);
        Assert.DoesNotContain('\r', text);
    }

    [Fact]
    public void Build_PresentOverview_IgnoresFallback()
    {
        var text = DocumentBuilder.Build(Make(), "SHOULD NOT APPEAR");
        Assert.DoesNotContain("SHOULD NOT APPEAR", text);
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        Assert.Equal(DocumentBuilder.Build(Make()), DocumentBuilder.Build(Make()));
    }
}