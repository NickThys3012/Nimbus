using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.OfpSettings;
using Nimbus.Application.Features.GoNoGoThresholds.Queries.GetMyGoNoGoThresholds;
using Nimbus.Contracts.DTOs.Features.FlightAssessment;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Features.FlightAssessment;

public sealed class FlightAssessmentService : IFlightAssessmentService
{
    private readonly ICurrentUserService _currentUser;
    private readonly IGoNoGoThresholdsRepository _thresholds;

    public FlightAssessmentService(IGoNoGoThresholdsRepository thresholds, ICurrentUserService currentUser)
    {
        _thresholds = thresholds;
        _currentUser = currentUser;
    }

    public async Task<FlightAssessmentDto> AssessAsync(FlightAssessmentInput input, CancellationToken ct = default)
    {
        var limits = await ResolveLimitsAsync(ct);
        return Map(input, FlightAssessor.Assess(input, limits));
    }

    public async Task<IReadOnlyList<FlightAssessmentDto>> AssessManyAsync(IReadOnlyList<FlightAssessmentInput> inputs, CancellationToken ct = default)
    {
        var limits = await ResolveLimitsAsync(ct);
        return inputs.Select(i => Map(i, FlightAssessor.Assess(i, limits))).ToList();
    }

    private async Task<GoNoGoLimits> ResolveLimitsAsync(CancellationToken ct)
    {
        var t = await GoNoGoThresholdsResolver.ResolveAsync(_thresholds, _currentUser.UserId, ct);
        return new GoNoGoLimits(t.WindYellowKt, t.WindRedKt, t.VisibilityYellowKm, t.VisibilityRedKm, t.CapeYellow, t.CapeRed);
    }

    // The OFP total goes through OfpWeightCalculator, the single home of that formula; the basic total, margin and
    // verdict stay exactly what FlightAssessor computed.
    private static FlightAssessmentDto Map(FlightAssessmentInput i, FlightAssessmentResult a)
    {
        var passengers = i.PassengerWeightsKg.Count;
        return new FlightAssessmentDto(
            a.TotalWeightKg, a.PassengersWeightKg, a.MarginKg, a.LiftSufficient, a.Verdict.ToString().ToLowerInvariant(),
            OfpWeightCalculator.EquipmentWeightKg(passengers, i.EquipmentWeightPerPassengerKg),
            OfpWeightCalculator.TotalWeightKg(a.TotalWeightKg, passengers, i.EquipmentWeightPerPassengerKg));
    }
}
