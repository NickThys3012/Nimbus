using MediatR;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Common.Ownership;
using Nimbus.Application.Features.Balloons;
using Nimbus.Application.Features.OfpSettings;
using Nimbus.Contracts.DTOs.Features.FlightPreparations;
using Nimbus.Contracts.Mappers;
using Nimbus.Domain.Entities;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Interfaces;
namespace Nimbus.Application.Features.FlightPreparations.Commands.CreateFlightPreparation;

/// <summary>
///     Creates a flight and takes its reference snapshot (issue #60): operator name and PIC weight from the caller's
///     profile, envelope/basket/burner/cylinder weights from the picked balloon and the per-passenger equipment weight
///     from the caller's OFP settings.
/// </summary>
/// <remarks>
///     Why copy instead of joining at read time: a flight's paperwork is a historical record. If the pilot later
///     replaces a burner, changes their profile or their OFP setting, a flight prepared before that must still show the
///     figures it was planned and assessed with. Reading through <c>BalloonId</c>/the profile would silently rewrite every
///     past flight. See docs/architecture.md, "Snapshot, not join". The snapshot is taken only here, on create; an update
///     never re-reads the balloon, profile or settings, so later edits of those never reach an existing flight.
/// </remarks>
public sealed class CreateFlightPreparationCommandHandler : IRequestHandler<CreateFlightPreparationCommand, FlightPreparationDto>
{
    private readonly IBalloonService _balloons;
    private readonly ICurrentUserService _currentUser;
    private readonly IFlightPreparationRepository _flights;
    private readonly IOfpSettingsRepository _ofpSettings;
    private readonly IUserProfileRepository _profiles;
    private readonly IRichTextSanitizer _sanitizer;

    public CreateFlightPreparationCommandHandler(
        IFlightPreparationRepository flights,
        ICurrentUserService currentUser,
        IRichTextSanitizer sanitizer,
        IUserProfileRepository profiles,
        IBalloonService balloons,
        IOfpSettingsRepository ofpSettings)
    {
        _flights = flights;
        _sanitizer = sanitizer;
        _currentUser = currentUser;
        _profiles = profiles;
        _balloons = balloons;
        _ofpSettings = ofpSettings;
    }

    public async Task<FlightPreparationDto> Handle(CreateFlightPreparationCommand request, CancellationToken ct)
    {
        // A flight is always the caller's own, even for an admin; a new one is always planned.
        var me = _currentUser.UserId;
        var flight = request.Flight.ApplyTo(new FlightPreparation { OwnerId = me, Status = FlightPreparationStatus.Planned });
        flight.PaxBriefingText = _sanitizer.Sanitize(flight.PaxBriefingText);

        await SnapshotProfileAsync(flight, me, ct);
        await SnapshotBalloonAsync(flight, me, ct);
        flight.OfpEquipmentWeightPerPassengerKg = (await _ofpSettings.GetByOwnerAsync(me, ct))?.EquipmentWeightPerPassengerKg
                                                  ?? OfpSettingsDefaults.EquipmentWeightPerPassengerKg;

        await _flights.AddAsync(flight, ct);
        return flight.MapToDto();
    }

    /// <summary>
    ///     The form pre-fills (and lets the pilot edit) operator name and PIC weight from the profile; values the request
    ///     leaves empty are taken from the caller's own profile here, so a client that sends nothing still gets them.
    /// </summary>
    private async Task SnapshotProfileAsync(FlightPreparation flight, Guid me, CancellationToken ct)
    {
        if (flight.OfpOperatorName is not null && flight.OfpPicWeightKg is not null) return;
        var profile = await _profiles.GetByOwnerAsync(me, ct);
        if (profile is null) return;
        flight.OfpOperatorName ??= string.IsNullOrWhiteSpace(profile.OperatorName) ? null : profile.OperatorName.Trim();
        flight.OfpPicWeightKg ??= profile.PicWeightKg;
    }

    /// <summary>
    ///     The form copies the balloon's weights when it is picked (and the pilot may adjust them); weights the request
    ///     leaves empty are copied from the balloon here. Only the caller's own balloon is ever read (never as admin), so
    ///     another user's balloon id snapshots nothing.
    /// </summary>
    private async Task SnapshotBalloonAsync(FlightPreparation flight, Guid me, CancellationToken ct)
    {
        if (flight.BalloonId is not { } balloonId || balloonId == Guid.Empty) return;
        if (flight.EnvelopeWeightKg is not null && flight.BasketWeightKg is not null &&
            flight.BurnerWeightKg is not null && flight.CylindersWeightKg is not null) return;

        var balloon = await _balloons.GetAsync(new Caller(me, false), balloonId, ct);
        if (balloon is null || balloon.OwnerId != me) return;
        flight.EnvelopeWeightKg ??= balloon.EnvelopeWeightKg;
        flight.BasketWeightKg ??= balloon.BasketWeightKg;
        flight.BurnerWeightKg ??= balloon.BurnerWeightKg;
        flight.CylindersWeightKg ??= balloon.CylindersWeightKg;
    }
}
