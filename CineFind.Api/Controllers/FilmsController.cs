using CineFind.Core;
using CineFind.Core.Search;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CineFind.Api.Controllers;

[ApiController]
public class FilmsController(CineFindDbContext db, IOptions<AiOptions> ai, IOptions<TasteOptions> taste) : ControllerBase
{
    // GET /api/films/lookup?title=incep&limit=8  -> only films that taste matching can use (embedded, current model)
    [HttpGet("/api/films/lookup")]
    [EnableRateLimiting("lookup")]
    public async Task<IActionResult> Lookup(
        [FromQuery] string? title, [FromQuery] int limit = 8, CancellationToken ct = default)
    {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 100)
        {
            ModelState.AddModelError("title", "Enter 1 to 100 characters.");
            return ValidationProblem(ModelState);
        }
        limit = Math.Clamp(limit, 1, 15);

        var escaped = title.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var contains = $"%{escaped}%";
        var prefix = $"{escaped}%";
        var model = ai.Value.EmbeddingModel;

        var rows = await db.Films.AsNoTracking()
            .Where(f => f.Embedding != null && f.EmbeddingModel == model && EF.Functions.ILike(f.Title, contains))
            .OrderByDescending(f => EF.Functions.ILike(f.Title, prefix))   // prefix matches first
            .ThenByDescending(f => f.VoteCount)
            .Take(limit)
            .Select(f => new { f.TmdbId, f.Title, f.Year, f.PosterPath })
            .ToListAsync(ct);

        return Ok(rows.Select(r => new
        {
            r.TmdbId, r.Title, r.Year,
            PosterPath = string.IsNullOrEmpty(r.PosterPath) ? null : r.PosterPath
        }));
    }

    // GET /api/films?ids=27205&ids=496243  -> card data for the picks in a shared taste link, in the requested order
    [HttpGet("/api/films")]
    [EnableRateLimiting("lookup")]
    public async Task<IActionResult> ByIds([FromQuery] int[] ids, CancellationToken ct = default)
    {
        var distinct = ids.Distinct().ToArray();
        var max = taste.Value.MaxSeeds;
        if (distinct.Length is 0 || distinct.Length > max)
        {
            ModelState.AddModelError("ids", $"Pick between 1 and {max} films.");
            return ValidationProblem(ModelState);
        }

        var model = ai.Value.EmbeddingModel;
        var rows = await db.Films.AsNoTracking()
            .Where(f => distinct.Contains(f.TmdbId) && f.Embedding != null && f.EmbeddingModel == model)
            .Select(f => new { f.TmdbId, f.Title, f.Year, f.PosterPath })
            .ToListAsync(ct);

        var byId = rows.ToDictionary(r => r.TmdbId);
        return Ok(distinct.Where(byId.ContainsKey).Select(id =>
        {
            var r = byId[id];
            return new
            {
                r.TmdbId, r.Title, r.Year,
                PosterPath = string.IsNullOrEmpty(r.PosterPath) ? null : r.PosterPath
            };
        }));
    }
}