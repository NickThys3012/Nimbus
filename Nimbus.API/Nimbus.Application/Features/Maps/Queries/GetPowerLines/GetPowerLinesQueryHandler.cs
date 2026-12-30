using MediatR;
using Nimbus.Application.Common.Exceptions;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Contracts.DTOs.Features.Maps;
namespace Nimbus.Application.Features.Maps.Queries.GetPowerLines;

/// <summary>
///     Issue #56. A bad box is a 400 (the endpoint's contract, not the usual 422). A good one is widened to the ~1 km cache grid
///     (<see cref="PowerLineArea.Snap" />) and handed to <see cref="IPowerLineSource" />, which caches it for 24 h and sends one
///     Overpass request at a time. A provider failure is a 502, which the map treats as "no overlay", never as a broken map.
/// </summary>
public sealed class GetPowerLinesQueryHandler : IRequestHandler<GetPowerLinesQuery, PowerLineCollectionDto>
{
    private readonly IPowerLineSource _source;

    public GetPowerLinesQueryHandler(IPowerLineSource source)
    {
        _source = source;
    }

    public async Task<PowerLineCollectionDto> Handle(GetPowerLinesQuery q, CancellationToken ct)
    {
        var requested = new BoundingBox(q.South, q.West, q.North, q.East);
        var problems = PowerLineArea.Problems(requested);
        if (problems.Count > 0) throw new BadRequestException(problems);

        var area = PowerLineArea.Snap(requested);
        var result = await _source.GetAsync(area, ct);
        if (!result.IsSuccess || result.Value is not { } lines)
            throw new ProviderUnavailableException("The power-line service");

        return new PowerLineCollectionDto("FeatureCollection", [area.West, area.South, area.East, area.North], [.. lines.Select(ToFeature)]);
    }

    private static PowerLineFeatureDto ToFeature(PowerLine l) =>
        new("Feature", $"way/{l.WayId}",
            new PowerLineGeometryDto("LineString", [.. l.Points.Select(p => (IReadOnlyList<double>)[p.Longitude, p.Latitude])]),
            new PowerLinePropertiesDto(l.VoltagesKv[0], l.VoltagesKv, l.Name, l.Operator));
}
