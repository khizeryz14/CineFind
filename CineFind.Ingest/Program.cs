using CineFind.Core;
using CineFind.Ingest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OllamaSharp;
using Pgvector.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddUserSecrets<Program>();

builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

var cfg = builder.Configuration;
builder.Services.AddDbContext<CineFindDbContext>(o =>
    o.UseNpgsql(cfg.GetConnectionString("Default"), n => n.UseVector()));

builder.Services.AddHttpClient<TmdbClient>(c =>
{
    c.BaseAddress = new Uri("https://api.themoviedb.org/3/");
    c.DefaultRequestHeaders.Authorization = new("Bearer", cfg["Tmdb:ReadAccessToken"]);
});

var ai = cfg.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ =>
    new OllamaApiClient(new Uri(ai.OllamaUrl), ai.EmbeddingModel));

builder.Services.AddHttpClient<WikipediaClient>(c =>
{
    var contact = cfg["Wikimedia:Contact"]
        ?? throw new InvalidOperationException("Set Wikimedia:Contact (email or URL) with dotnet user-secrets.");
    c.DefaultRequestHeaders.UserAgent.ParseAdd($"CineFind/0.1 ({contact}) dotnet");

    var token = cfg["Wikimedia:AccessToken"];
    if (!string.IsNullOrEmpty(token))
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
});

builder.Services.AddTransient<WikipediaRunner>();
builder.Services.AddTransient<IngestRunner>();
builder.Services.AddTransient<ChunkRunner>();
builder.Services.AddTransient<ExtrasRunner>();
builder.Services.AddTransient<PosterRunner>();
builder.Services.AddTransient<FranchiseRunner>();

using var host = builder.Build();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

using var scope = host.Services.CreateScope();
var mode = cfg["Mode"] ?? "ingest";

switch (mode)
{
    case "wiki-probe":
        await scope.ServiceProvider.GetRequiredService<WikipediaRunner>()
            .ProbeAsync(cfg.GetValue("Probe:Count", 30), cts.Token);
        break;
    case "wiki-titles":
        await scope.ServiceProvider.GetRequiredService<WikipediaRunner>()
            .TitlesAsync(cts.Token);
        break;
    case "wiki-sample":
        await scope.ServiceProvider.GetRequiredService<WikipediaRunner>().SampleAsync(cts.Token);
        break;
    case "wiki-plots":
        await scope.ServiceProvider.GetRequiredService<ChunkRunner>().PlotsAsync(cts.Token);
        break;
    case "wiki-embed":
        await scope.ServiceProvider.GetRequiredService<ChunkRunner>().EmbedAsync(cts.Token);
        break;
    case "extras-build":
        await scope.ServiceProvider.GetRequiredService<ExtrasRunner>().RunAsync(cts.Token);
        break;
    case "posters":
        await scope.ServiceProvider.GetRequiredService<PosterRunner>().RunAsync(cts.Token);
        break;
    case "franchise":
        await scope.ServiceProvider.GetRequiredService<FranchiseRunner>().RunAsync(cts.Token);
        break;                
    default:
        await scope.ServiceProvider.GetRequiredService<IngestRunner>().RunAsync(cts.Token);
        break;
}