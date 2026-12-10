using System.Diagnostics;
using CineFind.Core.Search;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CineFind.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SearchController(IFilmSearchService search, ILogger<SearchController> log) : ControllerBase
{
    public const int MaxQueryLength = 500;

    [HttpGet]
    [EnableRateLimiting("search")]
    public async Task<ActionResult<IReadOnlyList<SearchHit>>> Get(
        [FromQuery] string? q, [FromQuery] int limit = 5, CancellationToken ct = default)
    {
        q = q?.Trim();
        if (string.IsNullOrEmpty(q)) return Invalid("q is required.");
        if (q.Length > MaxQueryLength) return Invalid($"q must be at most {MaxQueryLength} characters.");

        limit = Math.Clamp(limit, 1, 20);

        var sw = Stopwatch.StartNew();
        var hits = await search.SearchAsync(q, limit, ct);

        // Counts and latency only: the query text is deliberately not logged.
        log.LogInformation("Search returned {Results} results in {ElapsedMs} ms (limit {Limit}, query length {QueryLength})",
            hits.Count, sw.ElapsedMilliseconds, limit, q.Length);

        return Ok(hits);
    }

    private ActionResult Invalid(string message) =>
        ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["q"] = [message] }));
}