using CineFind.Core.Wiki;

namespace CineFind.Tests;

public class PlotExtractorTests
{
    private const string Article =
        "Lead paragraph one about the film.\nLead paragraph two with awards.\n\n\n" +
        "== Plot ==\nFirst plot paragraph.\nSecond plot paragraph.\n\n\n" +
        "== Cast ==\n\nSomeone as Somebody\n\n\n" +
        "== Reception ==\nGood.\n";

    [Fact]
    public void ExtractPlot_ReturnsOnlyTextBetweenPlotAndNextSection() =>
        Assert.Equal("First plot paragraph.\nSecond plot paragraph.", PlotExtractor.ExtractPlot(Article));

    [Fact]
    public void ExtractPlot_KeepsSubsectionTextAndDropsItsHeading() =>
        Assert.Equal("Part one text.\nPart two text.",
            PlotExtractor.ExtractPlot("Lead.\n== Plot ==\nPart one text.\n=== Part two ===\nPart two text.\n== Cast ==\nX\n"));

    [Fact]
    public void ExtractPlot_AcceptsSynopsisHeading() =>
        Assert.Equal("Text here.", PlotExtractor.ExtractPlot("Lead.\n== Synopsis ==\nText here.\n== Cast ==\nX\n"));

    [Fact]
    public void ExtractPlot_PrefersPlotOverPremise() =>
        Assert.Equal("Plot text.",
            PlotExtractor.ExtractPlot("Lead.\n== Premise ==\nPremise text.\n== Plot ==\nPlot text.\n== Cast ==\nX\n"));

    [Fact]
    public void ExtractPlot_ReturnsNull_WhenThereIsNoPlotSection() =>
        Assert.Null(PlotExtractor.ExtractPlot("Lead.\n== Cast ==\nX\n"));

    [Fact]
    public void ExtractPlot_ReturnsNull_WhenPlotIsEmpty() =>
        Assert.Null(PlotExtractor.ExtractPlot("Lead.\n== Plot ==\n\n\n== Cast ==\nX\n"));

    [Fact]
    public void ExtractPlot_NormalizesLineEndingsAndWhitespace()
    {
        var plot = PlotExtractor.ExtractPlot("Lead.\r\n== Plot ==\r\nWord  with   spaces\u00A0here.\r\n== Cast ==\r\nX\r\n");
        Assert.Equal("Word with spaces here.", plot);
        Assert.DoesNotContain('\r', plot!);
    }

    [Fact]
    public void ExtractLead_ReturnsFirstParagraphOnly() =>
        Assert.Equal("Lead paragraph one about the film.", PlotExtractor.ExtractLead(Article));

    [Fact]
    public void ExtractLead_WorksWithoutAnyHeading() =>
        Assert.Equal("Only text.", PlotExtractor.ExtractLead("Only text."));
}