using System.Text;

namespace CineFind.Core;

public static class DocumentBuilder
{
    public static string Build(Film f, string? overviewFallback = null)
    {
        var overview = !string.IsNullOrWhiteSpace(f.Overview) ? f.Overview : overviewFallback;

        // No text to embed (curated film with no English overview and no Wikipedia Lead yet).
        // Callers treat "" as "not embeddable yet".
        if (string.IsNullOrWhiteSpace(overview)) return "";

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(f.Tagline)) sb.Append($"\"{f.Tagline}\"\n");
        sb.Append(Normalize(overview)).Append('\n');
        if (f.Genres.Length > 0)    sb.Append($"Genres: {string.Join(", ", f.Genres)}.\n");
        if (f.Directors.Length > 0) sb.Append($"Directed by {string.Join(", ", f.Directors)}.\n");
        if (f.LeadCast.Length > 0)  sb.Append($"Starring {string.Join(", ", f.LeadCast.Take(5))}.\n");
        if (f.Keywords.Length > 0)  sb.Append($"Themes: {string.Join(", ", f.Keywords.Take(10))}.\n");
        sb.Append(ReceptionPhrase(f.VoteAverage)).Append('\n');
        return sb.ToString();
    }

    // Always "\n", never the OS default, so the hash is identical on Windows, Linux and CI.
    private static string Normalize(string s) =>
        s.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    // Tiers are first guesses; tune against the Phase 3 eval set.
    private static string ReceptionPhrase(double voteAverage) => voteAverage switch
    {
        >= 8.0 => "Widely regarded as a classic.",
        >= 7.3 => "Critically acclaimed.",
        >= 6.5 => "Well received.",
        >= 5.5 => "Mixed reception.",
        _ => "Poorly received."
    };
}