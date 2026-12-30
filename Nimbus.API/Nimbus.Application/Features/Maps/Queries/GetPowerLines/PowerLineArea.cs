using FluentValidation.Results;
using Nimbus.Application.Common.Interfaces;
namespace Nimbus.Application.Features.Maps.Queries.GetPowerLines;

/// <summary>The rules for the area a power-line request may cover (issue #56).</summary>
public static class PowerLineArea
{
    /// <summary>
    ///     The cache grid, in degrees: 0.01 is about 1.1 km north-south and 0.7 km east-west at Belgian latitudes. Every box is widened
    ///     outwards to it, so maps of almost the same area share one cache entry, and nothing asked for is ever cut off.
    /// </summary>
    public const double GridDegrees = 0.01;

    /// <summary>
    ///     The widest box accepted, in degrees on each side (about 330 km north-south): a 2 h flight in strong wind with margin, but no
    ///     country-sized query that would be slow and heavy for the volunteer-run Overpass servers.
    /// </summary>
    public const double MaxSpanDegrees = 3;

    /// <summary>What is wrong with the box, or nothing. Inverted, out of range, empty and oversized boxes are refused.</summary>
    public static IReadOnlyList<ValidationFailure> Problems(BoundingBox b)
    {
        var problems = new List<ValidationFailure>();
        void Check(bool ok, string field, string message)
        {
            if (!ok) problems.Add(new ValidationFailure(field, message));
        }

        Check(double.IsFinite(b.South) && b.South is >= -90 and <= 90, "South", "'South' must be a latitude between -90 and 90.");
        Check(double.IsFinite(b.North) && b.North is >= -90 and <= 90, "North", "'North' must be a latitude between -90 and 90.");
        Check(double.IsFinite(b.West) && b.West is >= -180 and <= 180, "West", "'West' must be a longitude between -180 and 180.");
        Check(double.IsFinite(b.East) && b.East is >= -180 and <= 180, "East", "'East' must be a longitude between -180 and 180.");
        if (problems.Count > 0) return problems;

        Check(b.South < b.North, "North", "'North' must be north of 'South'.");
        Check(b.West < b.East, "East", "'East' must be east of 'West' (boxes across the date line are not supported).");
        if (problems.Count > 0) return problems;

        Check(b.North - b.South <= MaxSpanDegrees && b.East - b.West <= MaxSpanDegrees, "Bbox",
            $"The area may be at most {MaxSpanDegrees:0} degrees high and wide.");
        return problems;
    }

    /// <summary>The box widened outwards to the <see cref="GridDegrees" /> grid, and kept inside the valid range.</summary>
    public static BoundingBox Snap(BoundingBox b)
    {
        // Work in whole grid cells so 51.40 stays 51.40 instead of becoming 51.399999 and snapping a cell further out.
        static double Down(double v) => Math.Floor(Math.Round(v / GridDegrees, 6)) * GridDegrees;
        static double Up(double v) => Math.Ceiling(Math.Round(v / GridDegrees, 6)) * GridDegrees;
        static double R(double v) => Math.Round(v, 2);

        return new BoundingBox(
            R(Math.Max(-90, Down(b.South))), R(Math.Max(-180, Down(b.West))),
            R(Math.Min(90, Up(b.North))), R(Math.Min(180, Up(b.East))));
    }
}
