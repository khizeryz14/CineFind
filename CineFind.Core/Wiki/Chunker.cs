using System.Text.RegularExpressions;

namespace CineFind.Core.Wiki;

public static class Chunker
{
    public const string DocumentPrefix = "search_document: ";

    private static readonly Regex SentenceBoundary =
        new(@"(?<=[.!?][""”')\]]?)\s+(?=[A-Z""“‘(])", RegexOptions.Compiled);
    private static readonly Regex EndsWithAbbreviation =
        new(@"(?:\b(?:Mr|Mrs|Ms|Dr|St|Jr|Sr|vs|Col|Gen|Lt|Capt|Prof)|U\.S|U\.K)\.$", RegexOptions.Compiled);

    public static int CountWords(string s) =>
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// Newlines always end a sentence; "Mr." / "U.S." and similar don't.
    public static List<string> SplitSentences(string text)
    {
        var result = new List<string>();
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var merged = new List<string>();
            foreach (var piece in SentenceBoundary.Split(line).Where(p => p.Length > 0))
            {
                if (merged.Count > 0 && EndsWithAbbreviation.IsMatch(merged[^1]))
                    merged[^1] += " " + piece;
                else
                    merged.Add(piece);
            }
            result.AddRange(merged);
        }
        return result;
    }

    /// Packs whole sentences into chunks of at most ~targetWords (a single longer sentence stays whole).
    /// Each chunk after the first starts with the previous chunk's last sentences (up to overlapWords),
    /// so a fact that straddles a boundary appears intact in at least one chunk.
    public static List<string> Split(string text, int targetWords = 180, int overlapWords = 30)
    {
        var chunks = new List<string>();
        var current = new List<string>();
        int currentWords = 0;
        int fresh = 0; // sentences added since the last emit (not carried over)

        foreach (var s in SplitSentences(text))
        {
            int w = CountWords(s);

            if (currentWords + w > targetWords && fresh > 0)
            {
                chunks.Add(string.Join(" ", current));

                var carry = new List<string>();
                int carryWords = 0;
                for (int i = current.Count - 1; i >= 0; i--)
                {
                    int cw = CountWords(current[i]);
                    if (carryWords + cw > overlapWords) break;
                    carry.Insert(0, current[i]);
                    carryWords += cw;
                }
                current = carry;
                currentWords = carryWords;
                fresh = 0;
            }

            current.Add(s);
            currentWords += w;
            fresh++;
        }

        if (fresh > 0) chunks.Add(string.Join(" ", current)); // never a chunk made only of overlap
        return chunks;
    }
}