using System.Threading.RateLimiting;
using CineFind.Api;
using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.Configure<SearchOptions>(builder.Configuration.GetSection("Search"));
builder.Services.PostConfigure<SearchOptions>(o => o.IncludeDetails = true);   // API returns excerpts; Eval leaves it off
builder.Services.Configure<RateLimitSettings>(builder.Configuration.GetSection("RateLimit"));

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHealthChecks();

// CORS: only origins listed in Cors:AllowedOrigins (empty = none; same-origin needs no CORS).
// Read lazily from IConfiguration so environment variables and tests can override it.
builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>().Configure<IConfiguration>((o, cfg) =>
{
    var origins = cfg.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length > 0)
        o.AddDefaultPolicy(p => p.WithOrigins(origins).WithMethods("GET").WithHeaders("Content-Type"));
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    o.AddPolicy("search", ctx =>
    {
        var s = ctx.RequestServices.GetRequiredService<IOptions<RateLimitSettings>>().Value;
        return RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = s.PermitLimit,
                Window = TimeSpan.FromSeconds(s.WindowSeconds),
                QueueLimit = 0
            });
    });

        // Typeahead fires a request per pause in typing, so it gets a much larger budget than search.
    o.AddPolicy("lookup", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromSeconds(60),
                QueueLimit = 0
    }));

    o.OnRejected = async (ctx, ct) =>
    {
        var seconds = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry)
            ? (int)Math.Ceiling(retry.TotalSeconds) : 60;
        ctx.HttpContext.Response.Headers["Retry-After"] = seconds.ToString();
        ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await ctx.HttpContext.Response.WriteAsJsonAsync(
            new ProblemDetails { Status = 429, Title = "Too many requests. Slow down." },
            options: null, contentType: "application/problem+json", cancellationToken: ct);
    };
});

builder.Services.AddDbContext<CineFindDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Default"), n => n.UseVector()));

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
{
    var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;   // code defaults apply if config is missing
    return new OllamaApiClient(new Uri(ai.OllamaUrl), ai.EmbeddingModel);
});
builder.Services.AddScoped<IFilmSearchService, FilmSearchService>();
builder.Services.Configure<TasteOptions>(builder.Configuration.GetSection("Taste"));
builder.Services.AddScoped<ITasteService, TasteService>();

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseDefaultFiles();
app.UseStaticFiles();

if (app.Configuration.GetValue("HttpsRedirection", true)) app.UseHttpsRedirection();
app.UseCors();
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

public partial class Program { }