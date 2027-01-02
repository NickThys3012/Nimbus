namespace Nimbus.Contracts.DTOs.Features.FlightAssessment;

/// <summary>
///     Raw flight values to assess. Nothing here is an owner or user id; the user comes from the auth context.
///     <c>EquipmentWeightPerPassengerKg</c> is a saved flight's snapshot; leave it null for an unsaved flight and the
///     caller's current OFP setting is used.
/// </summary>
public record FlightAssessmentRequestDto(
    decimal EnvelopeWeightKg,
    decimal BasketWeightKg,
    decimal BurnerWeightKg,
    decimal CylindersWeightKg,
    decimal PilotWeightKg,
    List<decimal> PassengerWeightsKg,
    decimal TotalLiftKg,
    decimal? WindSpeedKt,
    decimal? VisibilityKm,
    decimal? CapeJPerKg,
    decimal? EquipmentWeightPerPassengerKg = null);

/// <summary>
///     The single assessment record every surface shows. <c>LiftSufficient</c> is null while no total lift is entered;
///     <c>GoNoGoVerdict</c> is "green", "yellow", "red" or "unknown". <c>OfpTotalWeightKg</c> is the OFP total: the basic
///     <c>TotalWeightKg</c> plus passengers x the per-passenger equipment weight (<c>OfpEquipmentWeightKg</c>); the margin and
///     the lift check always use the basic total.
/// </summary>
public record FlightAssessmentDto(
    decimal TotalWeightKg,
    decimal PassengersWeightKg,
    decimal MarginKg,
    bool? LiftSufficient,
    string GoNoGoVerdict,
    decimal OfpEquipmentWeightKg,
    decimal OfpTotalWeightKg);
