using FluentValidation;
using Nimbus.Application.Features.Weather;
namespace Nimbus.Application.Features.Trajectory.Queries.SimulateTrajectory;

public sealed class SimulateTrajectoryQueryValidator : AbstractValidator<SimulateTrajectoryQuery>
{
    public const int MaxCruiseAltitudes = 5;
    public const int MaxDurationMinutes = 12 * 60;

    public SimulateTrajectoryQueryValidator()
    {
        RuleFor(q => q.Request).NotNull();
        When(q => q.Request is not null, () =>
        {
            RuleFor(q => q.Request.LaunchLatitude).InclusiveBetween(-90, 90);
            RuleFor(q => q.Request.LaunchLongitude).InclusiveBetween(-180, 180);
            RuleFor(q => q.Request.AscentRateMps).GreaterThan(0).LessThanOrEqualTo(10);
            RuleFor(q => q.Request.DescentRateMps).GreaterThan(0).LessThanOrEqualTo(10);
            RuleFor(q => q.Request.DurationMinutes).InclusiveBetween(1, MaxDurationMinutes);
            RuleFor(q => q.Request.StepSeconds).InclusiveBetween(1, 600);
            // Duplicates are merged before counting, so 1500, 1500, 2500 is two altitudes. More than five is an error, never cut short.
            RuleFor(q => q.Request.CruiseAltitudesFt)
                .NotEmpty().WithMessage("Give at least one cruise altitude.")
                .Must(a => a is null || a.Distinct().Count() <= MaxCruiseAltitudes)
                .WithMessage(q => $"At most {MaxCruiseAltitudes} cruise altitudes can be compared at once; you gave {q.Request.CruiseAltitudesFt.Distinct().Count()}. Remove some and run again.");
            RuleForEach(q => q.Request.CruiseAltitudesFt).InclusiveBetween(1, 30000)
                .WithMessage("Each cruise altitude must be between 1 and 30000 ft.");
            RuleFor(q => q.Request.Model)
                .Must(m => string.IsNullOrWhiteSpace(m) || WindProfileMapper.SupportedModels.Contains(m.Trim()))
                .WithMessage($"'Model' must be one of: {string.Join(", ", WindProfileMapper.SupportedModels)}.");
        });
    }
}
