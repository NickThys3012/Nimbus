using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Contracts.DTOs.Features.Trajectory;
namespace Nimbus.Application.Features.Trajectory.MapImage;

/// <summary>
///     The name a rendered trajectory map is cached under (issue #58): a SHA-256 over everything that shapes the picture, so the
///     same input finds the same image and any change finds a new one.
///     <list type="bullet">
///         <item>the renderer's <see cref="ITrajectoryMapRenderer.CacheFingerprint" /> (drawing version and image settings);</item>
///         <item>the simulation's <see cref="TrajectorySimulationDto.GeneratedAtUtc" />, so re-running a simulation always gives a new key;</item>
///         <item>every drawn track: altitude, colour and each point, exactly as drawn.</item>
///     </list>
/// </summary>
public static class TrajectoryMapCacheKey
{
    private const string Prefix = "trajectory-map-";
    private const string Extension = ".png";

    /// <summary>The file name, <c>trajectory-map-{64 hex digits}.png</c>.</summary>
    public static string FileName(string rendererFingerprint, TrajectorySimulationDto simulation, IReadOnlyList<MapTrack> tracks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, "nimbus-trajectory-map\n");
        Append(hash, rendererFingerprint);
        Append(hash, "\n");
        // Ticks, not ToUniversalTime: a time read back without a zone must not shift with the server's time zone.
        Append(hash, simulation.GeneratedAtUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        Append(hash, "\n");
        foreach (var track in tracks)
        {
            Append(hash, string.Create(CultureInfo.InvariantCulture, $"{track.AltitudeFt}|{track.Color}|{track.Points.Count}|"));
            foreach (var (latitude, longitude) in track.Points)
                Append(hash, string.Create(CultureInfo.InvariantCulture, $"{latitude:R},{longitude:R};"));
            Append(hash, "\n");
        }
        return Prefix + Convert.ToHexStringLower(hash.GetHashAndReset()) + Extension;
    }

    private static void Append(IncrementalHash hash, string text) => hash.AppendData(Encoding.UTF8.GetBytes(text));
}
