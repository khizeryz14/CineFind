using System.Diagnostics;
using CineFind.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Pgvector;
using Testcontainers.PostgreSql;

namespace CineFind.Tests;

public static class DockerProbe
{
    public static readonly bool Available = Check();

    private static bool Check()
    {
        try
        {
            var psi = new ProcessStartInfo("docker", "version --format {{.Server.Version}}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}

/// Skips (instead of failing) when Docker is not running, so the laptop stays green.
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute() { if (!DockerProbe.Available) Skip = "Docker is not available"; }
}

public sealed class DockerTheoryAttribute : TheoryAttribute
{
    public DockerTheoryAttribute() { if (!DockerProbe.Available) Skip = "Docker is not available"; }
}

/// Query is always the unit vector at 0 degrees; film/chunk vectors sit at chosen angles,
/// so cosine distance = 1 - cos(angle) is known exactly.
public sealed class FixedEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly float[] _v = PgFixture.Angle(0).ToArray();

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = values.Select(_ => new Embedding<float>(_v)).ToList();
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(list));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

public sealed class PgFixture : IAsyncLifetime
{
    public const string Model = "test-model";
    private PostgreSqlContainer? _pg;
    public string ConnectionString { get; private set; } = "";

    public static Vector Angle(double degrees)
    {
        var v = new float[768];
        v[0] = (float)Math.Cos(degrees * Math.PI / 180);
        v[1] = (float)Math.Sin(degrees * Math.PI / 180);
        return new Vector(v);
    }

    public CineFindDbContext NewDb() => new(
        new DbContextOptionsBuilder<CineFindDbContext>()
            .UseNpgsql(ConnectionString, o => o.UseVector())
            .Options);

    public async Task InitializeAsync()
    {
        if (!DockerProbe.Available) return;   // tests are skipped; don't fail the fixture

        _pg = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await _pg.StartAsync();
        ConnectionString = _pg.GetConnectionString();

        await using var db = NewDb();
        await db.Database.MigrateAsync();     // real migrations, same as `dotnet ef database update`
        await SeedAsync(db);
    }

    public Task DisposeAsync() => _pg is null ? Task.CompletedTask : _pg.DisposeAsync().AsTask();

    private static Film F(int tmdbId, string title, int votes, double? angle, string model = Model) => new()
    {
        TmdbId = tmdbId, Title = title, Year = 2000, VoteCount = votes,
        Embedding = angle is null ? null : Angle(angle.Value),
        EmbeddingModel = model, DocumentText = "x", DocumentHash = "x",
        FetchedAtUtc = DateTime.UtcNow
    };

    private static FilmChunk C(string section, double angle, string model = Model, string text = "t") => new()
    {
        Section = section, ChunkIndex = 0, Text = text, TextHash = text,
        EmbeddingModel = model, Embedding = Angle(angle)
    };

    private static async Task SeedAsync(CineFindDbContext db)
    {
        var d = F(4, "D Chunk Rescued", 50, 80);
        d.Genres = ["Drama"]; d.Directors = ["Dir D"]; d.Overview = "Overview D."; d.WikipediaTitle = "D (film)"; d.PosterPath = "/d.jpg";
        d.Chunks.Add(C("Lead", 2, text: "best lead chunk"));
        d.Chunks.Add(C("Plot", 30, text: "far plot chunk"));
        var e = F(5, "E Cast Chunk Ignored", 50, 70);     e.Chunks.Add(C("Cast", 0));
        var g = F(7, "G No Film Vector", 50, null);       g.Chunks.Add(C("Lead", 0));
        var h = F(8, "H Other-Model Chunk", 50, 75);      h.Chunks.Add(C("Lead", 0, "other"));
        var a = F(1, "A Close Obscure", 10, 5);
        a.PosterPath = "";

        db.Films.AddRange(
            a,
            F(2, "B Mid Popular", 100_000, 15),
            F(3, "C Far Popular", 5_000_000, 60),
            d, e,
            F(6, "F Other Model", 50, 0, "other"),
            g, h);

        await db.SaveChangesAsync();
    }
}