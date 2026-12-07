using System.Security.Cryptography;
using System.Text;
using CineFind.Core;
using CineFind.Core.Wiki;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Pgvector;

namespace CineFind.Ingest;

public class ChunkRunner(
    WikipediaClient wiki,
    CineFindDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IConfiguration config)
{
    private const int TargetWords = 180, OverlapWords = 30, EmbedBatch = 32, ExpectedDims = 768;
    private readonly AiOptions _ai = config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
    private string _model => _ai.EmbeddingModel;

    // ---- Mode: wiki-plots (fetch article, build chunks, store without vectors) ----
    public async Task PlotsAsync(CancellationToken ct)
    {
        int limit = config.GetValue("Plots:Limit", int.MaxValue);
        var todo = await db.Films.AsNoTracking()
            .Where(f => f.WikipediaTitle != null && f.WikipediaFetchedAtUtc == null)
            .OrderByDescending(f => f.VoteCount)   // most-voted first, so an interrupted run keeps the important films
            .Select(f => new { f.Id, f.Title, f.Year, f.WikipediaTitle })
            .Take(limit)
            .ToListAsync(ct);
        Console.WriteLine($"{todo.Count} films to fetch.");

        int done = 0, withPlot = 0, withoutPlot = 0, chunkCount = 0;
        var noPlot = new List<string>();

        foreach (var f in todo)
        {
            ct.ThrowIfCancellationRequested();

            string? article;
            try { article = await wiki.GetArticleTextAsync(f.WikipediaTitle!, ct); }
            catch (WikimediaRateLimitedException ex)
            {
                Console.WriteLine($"\nStopped: {ex.Message}\nRe-run later; progress is saved.");
                break;
            }
            catch (HttpRequestException ex) { Console.WriteLine($"Failed {f.Title}: {ex.Message}"); continue; }

            var chunks = BuildChunks(article);

            await db.FilmArticles.Where(a => a.FilmId == f.Id).ExecuteDeleteAsync(ct);
            db.FilmArticles.Add(new FilmArticle
            {
                FilmId = f.Id,
                SourceTitle = f.WikipediaTitle!,
                Text = article ?? "",
                FetchedAtUtc = DateTime.UtcNow
            });

            await db.FilmChunks.Where(c => c.FilmId == f.Id).ExecuteDeleteAsync(ct);
            db.FilmChunks.AddRange(chunks.Select(c => new FilmChunk
            {
                FilmId = f.Id,
                Section = c.Section,
                ChunkIndex = c.Index,
                Text = c.Text,
                TextHash = Hash(c.Text),
                EmbeddingModel = ""
            }));
            await db.SaveChangesAsync(ct);
            await db.Films.Where(x => x.Id == f.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WikipediaFetchedAtUtc, (DateTime?)DateTime.UtcNow), ct);
            db.ChangeTracker.Clear();

            if (chunks.Any(c => c.Section == "Plot")) withPlot++;
            else { withoutPlot++; if (noPlot.Count < 25) noPlot.Add($"{f.Title} ({f.Year}) -> {f.WikipediaTitle}"); }
            chunkCount += chunks.Count;
            done++;

            if (done % 25 == 0)
                Console.WriteLine($"{done}/{todo.Count} | plot {withPlot} | no plot {withoutPlot} | chunks {chunkCount} | requests {wiki.RequestCount}");

            await Task.Delay(250, ct);
        }

        Console.WriteLine($"\nDone: {done} films | plot {withPlot} | no plot {withoutPlot} | chunks {chunkCount}");
        if (noPlot.Count > 0) Console.WriteLine("Films with no Plot section (up to 25):\n  " + string.Join("\n  ", noPlot));
    }

    // ---- Mode: wiki-embed (embed chunks that have no vector yet) ----
    public async Task EmbedAsync(CancellationToken ct)
    {
        int total = 0;
        var sections = (config["Embed:Sections"] ?? "Lead,Plot").Split(',');
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var batch = await db.FilmChunks
                .Where(c => c.Embedding == null || c.EmbeddingModel != _model)
                .Where(c => sections.Contains(c.Section))
                .OrderBy(c => c.Id)
                .Take(EmbedBatch)
                .ToListAsync(ct);
            if (batch.Count == 0) break;

            var generated = await embedder.GenerateAsync(
                batch.Select(c => _ai.DocumentPrefix + c.Text).ToArray(), cancellationToken: ct);
            if (generated.Count != batch.Count)
                throw new InvalidOperationException("Embedding count does not match chunk count.");

            for (int i = 0; i < batch.Count; i++)
            {
                var v = generated[i].Vector.ToArray();
                if (v.Length != ExpectedDims)
                    throw new InvalidOperationException($"Expected {ExpectedDims} dimensions, got {v.Length}.");
                batch[i].Embedding = new Vector(v);
                batch[i].EmbeddingModel = _model;
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count;
            if (total % 320 == 0) Console.WriteLine($"embedded {total}");
        }
        Console.WriteLine($"Done. {total} chunks embedded.");
    }

    private static List<(string Section, int Index, string Text)> BuildChunks(string? article)
    {
        var result = new List<(string Section, int Index, string Text)>();
        if (string.IsNullOrWhiteSpace(article)) return result;

        var lead = PlotExtractor.ExtractLead(article);
        if (!string.IsNullOrWhiteSpace(lead))
            result.AddRange(Chunker.Split(lead, TargetWords, OverlapWords).Select((t, i) => ("Lead", i, t)));

        var plot = PlotExtractor.ExtractPlot(article);
        if (!string.IsNullOrWhiteSpace(plot))
            result.AddRange(Chunker.Split(plot, TargetWords, OverlapWords).Select((t, i) => ("Plot", i, t)));

        return result;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}