using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;
using Nimbus.Contracts.DTOs.Features.Trajectory;
namespace Nimbus.API.Controllers;

/// <summary>Predicted flight paths from the wind forecast. Computed on request; nothing is stored and no user data is read.</summary>
[ApiController]
[Route("api/trajectory")]
[Authorize]
public class TrajectoryController : ControllerBase
{
    private readonly ISender _mediator;

    public TrajectoryController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    ///     Simulates ascent, cruise and descent for each cruise altitude (at most five) through the hourly wind forecast. 422 for
    ///     invalid input or an unsupported model. No wind data (provider down, launch out of the model's range) is a 200 whose
    ///     trajectories have no points, with <c>windHours: 0</c>.
    /// </summary>
    [HttpPost("simulate")]
    public async Task<ActionResult<TrajectorySimulationDto>> Simulate([FromBody] SimulateTrajectoryRequestDto request, CancellationToken ct)
    {
        return Ok(await _mediator.Send(new SimulateTrajectoryQuery(request), ct));
    }
}
