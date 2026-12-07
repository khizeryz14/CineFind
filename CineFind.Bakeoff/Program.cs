using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OllamaSharp;
using Pgvector;
using Pgvector.Npgsql;

var cfg = new ConfigurationBuilder().AddUserSecrets<Program>().AddEnvironmentVariables().Build();

ModelProfile[] profiles =
[
    new("nomic",  "nomic-embed-text",     768,  "search_document: ", "search_query: "),
    new("qwen06", "qwen3-embedding:0.6b", 1024, "", "Instruct: Given a short description of a movie, retrieve the plot passage of that movie\nQuery:"),
    new("bgem3",  "bge-m3",               1024, "", ""),
    new("gemma",  "embeddinggemma",       768,  "title: none | text: ", "task: search result | query: "),
    new("mxbai",  "mxbai-embed-large",    1024, "", "Represent this sentence for searching relevant passages: "),
];

var slug = cfg["Bakeoff:Model"] ?? throw new InvalidOperationException("Set Bakeoff__Model to one of: " + string.Join(", ", profiles.Select(p => p.Slug)));
var profile = profiles.Single(p => p.Slug == slug);
profile = profile with { Tag = cfg["Bakeoff:Tag"] ?? profile.Tag };

var chunksT = $"bk_{profile.Slug}_chunks";
var filmsT = $"bk_{profile.Slug}_films";
string[] sections = ["Lead", "Plot"];

var dsb = new NpgsqlDataSourceBuilder(cfg.GetConnectionString("Default"));
dsb.UseVector();
await using var ds = dsb.Build();

IEmbeddingGenerator<string, Embedding<float>> embedder =
    new OllamaApiClient(new Uri(cfg["Ai:OllamaUrl"] ?? "http://localhost:11434"), profile.Tag);

Console.WriteLine($"Model {profile.Slug} ({profile.Tag}), {profile.Dims} dims, mode {cfg["Mode"]}");

switch (cfg["Mode"])
{
    case "embed": await EmbedAllAsync(); break;
    case "eval":  await EvalAsync(); break;
    default: Console.WriteLine("Set Mode=embed or Mode=eval"); break;
}

// ---------------------------------------------------------------- embed
async Task<float[][]> EmbedTexts(IEnumerable<string> texts) =>
    (await embedder.GenerateAsync(texts.ToList())).Select(e => e.Vector.ToArray()).ToArray();

async Task Exec(string sql) { await using var c = ds.CreateCommand(sql); await c.ExecuteNonQueryAsync(); }

async Task EmbedAllAsync()
{
    await Exec($"CREATE TABLE IF NOT EXISTS {chunksT} (chunk_id int PRIMARY KEY, film_id int NOT NULL, section text NOT NULL, embedding vector({profile.Dims}) NOT NULL)");
    await Exec($"CREATE TABLE IF NOT EXISTS {filmsT} (film_id int PRIMARY KEY, embedding vector({profile.Dims}) NOT NULL)");

    var sw = Stopwatch.StartNew();
    int total = 0;

    // Chunks (resumable: only rows not yet in the bake-off table).
    while (true)
    {
        var rows = new List<(int Id, int FilmId, string Section, string Text)>();
        await using (var cmd = ds.CreateCommand($@"SELECT c.""Id"", c.""FilmId"", c.""Section"", c.""Text"" FROM ""FilmChunks"" c
                WHERE c.""Section"" = ANY(@s) AND NOT EXISTS (SELECT 1 FROM {chunksT} b WHERE b.chunk_id = c.""Id"")
                ORDER BY c.""Id"" LIMIT 32"))
        {
            cmd.Parameters.AddWithValue("s", sections);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) rows.Add((r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3)));
        }
        if (rows.Count == 0) break;

        var vecs = await EmbedTexts(rows.Select(x => profile.DocPrefix + x.Text));
        for (int i = 0; i < rows.Count; i++)
        {
            await using var ins = ds.CreateCommand($"INSERT INTO {chunksT} (chunk_id, film_id, section, embedding) VALUES (@a, @b, @c, @d) ON CONFLICT DO NOTHING");
            ins.Parameters.AddWithValue("a", rows[i].Id);
            ins.Parameters.AddWithValue("b", rows[i].FilmId);
            ins.Parameters.AddWithValue("c", rows[i].Section);
            ins.Parameters.AddWithValue("d", new Vector(vecs[i]));
            await ins.ExecuteNonQueryAsync();
        }
        total += rows.Count;
        if (total % 640 == 0) Console.WriteLine($"{total} texts | {total / sw.Elapsed.TotalSeconds:F1}/s");
    }

    // Film-level documents (stored text starts with nomic's "search_document: " prefix, which we strip).
    while (true)
    {
        var rows = new List<(int Id, string Text)>();
        await using (var cmd = ds.CreateCommand($@"SELECT f.""Id"", f.""DocumentText"" FROM ""Films"" f
                WHERE f.""DocumentText"" <> '' AND NOT EXISTS (SELECT 1 FROM {filmsT} b WHERE b.film_id = f.""Id"")
                ORDER BY f.""Id"" LIMIT 32"))
        {
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var t = r.GetString(1);
                rows.Add((r.GetInt32(0), t.StartsWith("search_document: ") ? t["search_document: ".Length..] : t));
            }
        }
        if (rows.Count == 0) break;

        var vecs = await EmbedTexts(rows.Select(x => profile.DocPrefix + x.Text));
        for (int i = 0; i < rows.Count; i++)
        {
            await using var ins = ds.CreateCommand($"INSERT INTO {filmsT} (film_id, embedding) VALUES (@a, @b) ON CONFLICT DO NOTHING");
            ins.Parameters.AddWithValue("a", rows[i].Id);
            ins.Parameters.AddWithValue("b", new Vector(vecs[i]));
            await ins.ExecuteNonQueryAsync();
        }
        total += rows.Count;
    }

    Console.WriteLine($"Done: {total} texts in {sw.Elapsed.TotalMinutes:F1} min ({total / Math.Max(sw.Elapsed.TotalSeconds, 1):F1}/s)");
}

// ---------------------------------------------------------------- eval (Combined, no popularity)
async Task EvalAsync()
{
    var golden = JsonSerializer.Deserialize<List<GoldenItem>>(
        File.ReadAllText(cfg["Golden"] ?? "eval/golden.json"),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

    var voteRank = new Dictionary<string, int>();
    int pos = 0;
    await using (var cmd = ds.CreateCommand(@"SELECT ""Title"", ""Year"" FROM ""Films"" ORDER BY ""VoteCount"" DESC"))
    await using (var r = await cmd.ExecuteReaderAsync())
        while (await r.ReadAsync())
            voteRank.TryAdd($"{r.GetString(0)} ({(r.IsDBNull(1) ? "" : r.GetInt32(1).ToString())})", ++pos);

    var split = cfg["Eval:Split"];
    if (!string.IsNullOrWhiteSpace(split))
        golden = golden.Where(g => string.Equals(g.Split ?? "tune", split, StringComparison.OrdinalIgnoreCase)).ToList();

    var sql = $@"SELECT f.""Title"", f.""Year"", LEAST(fe.embedding <=> @q, COALESCE(ce.dist, 2)) AS dist
                 FROM ""Films"" f
                 JOIN {filmsT} fe ON fe.film_id = f.""Id""
                 LEFT JOIN (SELECT c.film_id, MIN(c.embedding <=> @q) AS dist FROM {chunksT} c GROUP BY c.film_id) ce ON ce.film_id = f.""Id""
                 ORDER BY dist LIMIT 50";

    var results = new List<Result>();
    foreach (var g in golden)
    {
        var qv = (await EmbedTexts([profile.QueryPrefix + g.Query]))[0];

        var hits = new List<(string Title, string Year, double Dist)>();
        await using (var cmd = ds.CreateCommand(sql))
        {
            cmd.Parameters.AddWithValue("q", new Vector(qv));
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                hits.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetInt32(1).ToString(), r.GetDouble(2)));
        }

        int idx = hits.FindIndex(h => $"{h.Title} ({h.Year})" == g.Expected);
        int? rank = idx >= 0 ? idx + 1 : null;
        double spread = hits.Count > 1 ? hits[^1].Dist - hits[0].Dist : 0;   // top-1 similarity minus 50th
        results.Add(new Result(g, rank, Fame(voteRank.GetValueOrDefault(g.Expected, int.MaxValue)), spread));

        if (rank is null)
            Console.WriteLine($"[{g.Type} | {Fame(voteRank[g.Expected])}] miss: {g.Expected} | got: {string.Join(" | ", hits.Take(3).Select(h => $"{h.Title} ({h.Year}) {1 - h.Dist:F3}"))}");
    }

    Console.WriteLine($"\n===== {profile.Slug} ({profile.Tag}) | Combined, w=0 | mean score spread top1-top50: {results.Average(r => r.Spread):F3} =====");
    PrintMetrics("Overall", results);
    PrintMetrics("Excl. meta", results.Where(r => r.Item.Type != "meta").ToList());
    foreach (var (title, key) in new (string, Func<Result, string>)[]
             { ("BY TYPE", r => r.Item.Type ?? "?"), ("BY FAME", r => r.Fame), ("BY SPLIT", r => r.Item.Split ?? "tune") })
    {
        Console.WriteLine($"-- {title}");
        foreach (var g in results.GroupBy(key).OrderBy(g => g.Key)) PrintMetrics(g.Key, g.ToList());
    }
}

static string Fame(int voteRank) => voteRank <= 500 ? "1-famous" : voteRank <= 2000 ? "2-mid" : "3-obscure";

static void PrintMetrics(string label, List<Result> data)
{
    int n = data.Count;
    if (n == 0) { Console.WriteLine($"{label,-17} none"); return; }
    string P(int k) => $"{(double)k / n * 100,5:F1}% ({k,2}/{n,-2})";
    double mrr = data.Average(r => r.Rank is <= 10 ? 1.0 / r.Rank.Value : 0.0);
    Console.WriteLine($"{label,-17} | Top-1: {P(data.Count(r => r.Rank == 1))} | Top-5: {P(data.Count(r => r.Rank <= 5))} | " +
                      $"Top-10: {P(data.Count(r => r.Rank <= 10))} | Recall@50: {P(data.Count(r => r.Rank.HasValue))} | MRR@10: {mrr,5:F3}");
}

record ModelProfile(string Slug, string Tag, int Dims, string DocPrefix, string QueryPrefix);
record GoldenItem(string Query, string Expected, string? Type, string? Split);
record Result(GoldenItem Item, int? Rank, string Fame, double Spread);