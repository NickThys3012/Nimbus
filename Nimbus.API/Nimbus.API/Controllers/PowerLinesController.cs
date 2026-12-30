using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Nimbus.Application.Features.Maps.Queries.GetPowerLines;
using Nimbus.Contracts.DTOs.Features.Maps;
namespace Nimbus.API.Controllers;

/// <summary>High-voltage power lines for the map's hazard overlay (issue #56). Public OpenStreetMap data; nothing is stored per user.</summary>
[ApiController]
[Route("api/power-lines")]
[Authorize]
public class PowerLinesController : ControllerBase
{
    private readonly ISender _mediator;

    public PowerLinesController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    ///     Overhead lines of about 110 kV and more inside a bounding box, as a GeoJSON FeatureCollection of LineStrings. The box is
    ///     widened to a ~1 km grid and cached for 24 h. 400 for an inverted, out-of-range or oversized box (at most 3 by 3 degrees);
    ///     502 when Overpass cannot answer, which the map shows as "overlay unavailable"; 429 when asking too fast.
    /// </summary>
    [HttpGet]
    [EnableRateLimiting(AuthorizationPolicies.PowerLinesRateLimit)]
    public async Task<ActionResult<PowerLineCollectionDto>> Get(
        [FromQuery] double south, [FromQuery] double west, [FromQuery] double north, [FromQuery] double east, CancellationToken ct)
    {
        return Ok(await _mediator.Send(new GetPowerLinesQuery(south, west, north, east), ct));
    }
}
