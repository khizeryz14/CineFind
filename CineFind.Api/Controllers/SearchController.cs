using Microsoft.AspNetCore.Mvc;
using CineFind.Core.Search;

namespace CineFind.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SearchController(IFilmSearchService search) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SearchHit>>> Get(
        [FromQuery] string q, [FromQuery] int limit = 5, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q)) return BadRequest("q is required.");
        return Ok(await search.SearchAsync(q.Trim(), Math.Clamp(limit, 1, 20), ct));
    }
}