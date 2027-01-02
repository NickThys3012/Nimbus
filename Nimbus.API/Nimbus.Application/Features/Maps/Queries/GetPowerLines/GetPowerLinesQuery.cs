using MediatR;
using Nimbus.Contracts.DTOs.Features.Maps;
namespace Nimbus.Application.Features.Maps.Queries.GetPowerLines;

/// <summary>The high-voltage power lines in a box, as GeoJSON (issue #56). Reads public map data only; stores nothing per user.</summary>
public sealed record GetPowerLinesQuery(double South, double West, double North, double East) : IRequest<PowerLineCollectionDto>;
