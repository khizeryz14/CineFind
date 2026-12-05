using System.Text.RegularExpressions;

namespace CineFind.Core.Wiki;

public static class PlotExtractor
{
    // Priority order: the first title found wins.
    private static readonly string[] PlotHeadings =
        ["plot", "plot summary", "synopsis", "premise", "story", "storyline", "summary"];

    private static readonly Regex Heading =
        new(@"^(={2,6})[ \t]*(.+?)[ \t]*\1[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"[ \t]{2,}", RegexOptions.Compiled);

    /// First paragraph of the article (text before the first heading), or null.
    public static string? ExtractLead(string article)
    {
        var text = Normalize(article);
        var m = Heading.Match(text);
        var lead = m.Success ? text[..m.Index] : text;
        var first = lead.Split('\n').Select(CleanLine).FirstOrDefault(l => l.Length > 0);
        return first;
    }

    /// Text of the plot section: from its level-2 heading to the next level-2 heading. Sub-headings
    /// inside the plot are dropped but their text stays. Null when there is no (or an empty) plot.
    public static string? ExtractPlot(string article)
    {
        var text = Normalize(article);
        var headings = Heading.Matches(text);

        foreach (var wanted in PlotHeadings)
        {
            for (int i = 0; i < headings.Count; i++)
            {
                var h = headings[i];
                if (h.Groups[1].Length != 2) continue;
                if (!h.Groups[2].Value.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase)) continue;

                int start = h.Index + h.Length;
                int end = text.Length;
                for (int j = i + 1; j < headings.Count; j++)
                    if (headings[j].Groups[1].Length == 2) { end = headings[j].Index; break; }

                var body = Heading.Replace(text[start..end], "");
                var lines = body.Split('\n').Select(CleanLine).Where(l => l.Length > 0);
                var result = string.Join("\n", lines);
                return result.Length == 0 ? null : result;
            }
        }
        return null;
    }

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string CleanLine(string l) => Spaces.Replace(l.Replace('\u00A0', ' '), " ").Trim();
}