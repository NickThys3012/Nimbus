using System.Text.Json;
using Nimbus.Contracts.DTOs.Features.Trajectory;
namespace Nimbus.Application.Features.Trajectory.MapImage;

/// <summary>
///     What <c>FlightPreparation.TrajectoryJson</c> holds: the <see cref="TrajectorySimulationDto" /> of the last simulation, in the
///     API's JSON shape (camelCase). The simulation autosave (issue #59) writes it with <see cref="Serialize" />; the map renderer
///     (issue #57) and the PDF read it back with <see cref="TryParse" />.
/// </summary>
public static class TrajectoryJsonFormat
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(TrajectorySimulationDto simulation) => JsonSerializer.Serialize(simulation, Options);

    /// <summary>The stored simulation, or null when there is none or it cannot be read (an older or damaged document).</summary>
    public static TrajectorySimulationDto? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var simulation = JsonSerializer.Deserialize<TrajectorySimulationDto>(json, Options);
            return simulation?.Trajectories is null ? null : simulation;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
