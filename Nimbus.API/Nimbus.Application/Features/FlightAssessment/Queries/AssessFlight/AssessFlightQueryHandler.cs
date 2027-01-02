using MediatR;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.OfpSettings;
using Nimbus.Contracts.DTOs.Features.FlightAssessment;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.Services;
namespace Nimbus.Application.Features.FlightAssessment.Queries.AssessFlight;

public sealed class AssessFlightQueryHandler : IRequestHandler<AssessFlightQuery, FlightAssessmentDto>
{
    private readonly ICurrentUserService _currentUser;
    private readonly IOfpSettingsRepository _ofpSettings;
    private readonly IFlightAssessmentService _service;

    public AssessFlightQueryHandler(IFlightAssessmentService service, IOfpSettingsRepository ofpSettings, ICurrentUserService currentUser)
    {
        _service = service;
        _ofpSettings = ofpSettings;
        _currentUser = currentUser;
    }

    public async Task<FlightAssessmentDto> Handle(AssessFlightQuery request, CancellationToken ct)
    {
        var f = request.Flight;
        // A saved flight sends its own snapshot; an unsaved one has none yet, so the caller's current setting applies
        // (the same value the flight will snapshot when it is created).
        var equipment = f.EquipmentWeightPerPassengerKg
                        ?? (await _ofpSettings.GetByOwnerAsync(_currentUser.UserId, ct))?.EquipmentWeightPerPassengerKg
                        ?? OfpSettingsDefaults.EquipmentWeightPerPassengerKg;
        var input = new FlightAssessmentInput(
            f.EnvelopeWeightKg, f.BasketWeightKg, f.BurnerWeightKg, f.CylindersWeightKg, f.PilotWeightKg,
            f.PassengerWeightsKg, f.TotalLiftKg, f.WindSpeedKt, f.VisibilityKm, f.CapeJPerKg, equipment);
        return await _service.AssessAsync(input, ct);
    }
}
