using CineFind.Core.Search;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace CineFind.Api.Controllers;

[ApiController]
public class TasteController(ITasteService taste, IOptions<TasteOptions> options) : ControllerBase
{
    // GET /api/taste?ids=27205&ids=496243&limit=10&excludeFranchise=true


    [HttpGet("/api/taste")]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> Get(
        [FromQuery] int[] ids, [FromQuery] int limit = 10, [FromQuery] bool excludeFranchise = true,
        CancellationToken ct = default)
    {
        var distinct = ids.Distinct().ToArray();
        var max = options.Value.MaxSeeds;
        if (distinct.Length is 0 || distinct.Length > max)
        {
            ModelState.AddModelError("ids", $"Pick between 1 and {max} films.");
            return ValidationProblem(ModelState);
        }

        var result = await taste.RecommendAsync(distinct, Math.Clamp(limit, 1, 20), excludeFranchise, ct);

        if (result.RejectedSeeds.Count > 0)
        {
            ModelState.AddModelError("ids", $"Unknown or unsearchable film ids: {string.Join(", ", result.RejectedSeeds)}.");
            return ValidationProblem(ModelState);
        }
        if (result.SeedsCancelOut)
            return Problem(statusCode: 422, title: "These films pull in opposite directions. Try a different mix.");

        return Ok(result.Hits);
    }
}