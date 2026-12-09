using System.Text.Json;
using System.Text.RegularExpressions;

namespace CineFind.Core;

public record GoldenItem(string Query, string Expected, string? Type, string? Split);

public static partial class GoldenSet
{
    public static readonly string[] Types = ["plot", "vibe", "detail", "meta"];
    public static readonly string[] Splits = ["tune", "test"];

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [GeneratedRegex(@"^\S.*\(\d{4}\)$")]
    private static partial Regex LabelShape();

    public static List<GoldenItem> Parse(string json) =>
        JsonSerializer.Deserialize<List<GoldenItem>>(json, Json) ?? [];

    public static List<GoldenItem> Load(string path) => Parse(File.ReadAllText(path));

    /// Structural checks only (no DB). Returns human-readable problems; empty = valid.
    public static List<string> Validate(IReadOnlyList<GoldenItem> items)
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < items.Count; i++)
        {
            var g = items[i];
            string at = $"#{i + 1}";

            if (string.IsNullOrWhiteSpace(g.Query))
                problems.Add($"{at}: empty query");
            else if (!seen.Add(g.Query.Trim()))
                problems.Add($"{at}: duplicate query \"{g.Query}\"");

            if (string.IsNullOrWhiteSpace(g.Expected) || !LabelShape().IsMatch(g.Expected))
                problems.Add($"{at}: expected must look like 'Title (Year)', got \"{g.Expected}\"");

            if (g.Type is null || !Types.Contains(g.Type))
                problems.Add($"{at}: type must be one of {string.Join("/", Types)}, got \"{g.Type}\"");

            if (g.Split is not null && !Splits.Contains(g.Split, StringComparer.OrdinalIgnoreCase))
                problems.Add($"{at}: split must be tune/test or absent, got \"{g.Split}\"");
        }

        return problems;
    }
}