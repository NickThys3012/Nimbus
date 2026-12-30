using FluentValidation;
namespace Nimbus.Application.Features.Maps.Queries.GetMapTile;

/// <summary>Only real tiles reach the provider: zoom 0 to <see cref="MaxZoom" />, and x and y inside that zoom's 2^z by 2^z grid.</summary>
public sealed class GetMapTileQueryValidator : AbstractValidator<GetMapTileQuery>
{
    /// <summary>The deepest zoom the standard OpenStreetMap tile server offers.</summary>
    public const int MaxZoom = 19;

    public GetMapTileQueryValidator()
    {
        RuleFor(q => q.Z).InclusiveBetween(0, MaxZoom);
        RuleFor(q => q.X).Must((q, x) => x >= 0 && x < GridSize(q.Z)).WithMessage("'X' is outside the tile grid for this zoom.");
        RuleFor(q => q.Y).Must((q, y) => y >= 0 && y < GridSize(q.Z)).WithMessage("'Y' is outside the tile grid for this zoom.");
    }

    private static long GridSize(int z) => z is >= 0 and <= MaxZoom ? 1L << z : 0;
}
