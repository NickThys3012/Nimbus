using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nimbus.Application.Features.Maps.Queries.GetMapTile;
namespace Nimbus.API.Controllers;

/// <summary>
///     Same-origin proxy for the map tiles (issue #55), so the browser never calls the tile server itself: our identifying user agent,
///     our cache, and no third-party request from the page. Signed-in users only, rate limited per client. The SPA loads tiles
///     through its HTTP client so the access token travels with them. Left out of the OpenAPI document: it serves images, not JSON.
/// </summary>
[ApiController]
[Route("api/map-tiles")]
[Authorize]
[ApiExplorerSettings(IgnoreApi = true)]
public class MapTilesController : ControllerBase
{
    private readonly ISender _mediator;

    public MapTilesController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>One 256-pixel tile. 422 outside the tile grid, 502 when the tile server cannot deliver, 429 when asking too fast.</summary>
    [HttpGet("{z:int}/{x:int}/{y:int}")]
    [EnableRateLimiting(AuthorizationPolicies.MapTilesRateLimit)]
    public async Task<IActionResult> Get(int z, int x, int y, CancellationToken ct)
    {
        var tile = await _mediator.Send(new GetMapTileQuery(z, x, y), ct);
        // Private: the response sits behind sign-in. The browser may keep it as long as our own cache still would.
        Response.Headers.CacheControl = string.Create(CultureInfo.InvariantCulture, $"private, max-age={(long)tile.MaxAge.TotalSeconds}");
        return File(tile.Content, tile.ContentType);
    }
}
