using MediatR;
using Nimbus.Contracts.DTOs.Features.Trajectory;
namespace Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;

/// <summary>Predicts the flight path for each requested cruise altitude from the hourly wind forecast. Reads only, stores nothing.</summary>
public sealed record SimulateTrajectoryQuery(SimulateTrajectoryRequestDto Request) : IRequest<TrajectorySimulationDto>;
