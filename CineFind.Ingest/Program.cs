using CineFind.Core;
using CineFind.Ingest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OllamaSharp;
using Pgvector.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddUserSecrets<Program>();

var cfg = builder.Configuration;
builder.Services.AddDbContext<CineFindDbContext>(o =>
    o.UseNpgsql(cfg.GetConnectionString("Default"), n => n.UseVector()));

builder.Services.AddHttpClient<TmdbClient>(c =>
{
    c.BaseAddress = new Uri("https://api.themoviedb.org/3/");
    c.DefaultRequestHeaders.Authorization = new("Bearer", cfg["Tmdb:ReadAccessToken"]);
});

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ =>
    new OllamaApiClient(new Uri(cfg["Ai:OllamaUrl"] ?? "http://localhost:11434"),
                        cfg["Ai:EmbeddingModel"] ?? "nomic-embed-text"));

builder.Services.AddTransient<IngestRunner>();

using var host = builder.Build();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

using var scope = host.Services.CreateScope();
await scope.ServiceProvider.GetRequiredService<IngestRunner>().RunAsync(cts.Token);