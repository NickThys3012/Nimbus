using Nimbus.Application.Common;
using Nimbus.Application.Common.Exceptions;
using Microsoft.Extensions.Logging.Abstractions;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Balloons;
using Nimbus.Application.Features.FlightPreparations;
using Nimbus.Application.Features.FlightPreparations.Commands.CreateFlightPreparation;
using Nimbus.Application.Features.FlightPreparations.Commands.UpdateFlightPreparation;
using Nimbus.Application.Features.FlightPreparations.Queries.GetFlightPreparation;
using Nimbus.Contracts.DTOs.Features.FlightPreparations;
using Nimbus.Contracts.Mappers;
using Nimbus.Domain.Entities;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Interfaces;
namespace Nimbus.Application.Tests;

/// <summary>Saving and loading the dossier: owner scoping, form-owned vs. untouched columns, mapping and field rules.</summary>
public class FlightPreparationSaveTests
{
    private static FlightPreparationRequestDto Req() => new()
    {
        Title = "  Weelde · avondvlucht ",
        BalloonId = Guid.NewGuid(),
        PilotId = Guid.NewGuid(),
        LaunchLocationId = Guid.NewGuid(),
        FlightDate = new DateOnly(2026, 8, 8),
        FlightTime = new TimeOnly(18, 45),
        WindSpeedKt = 6.5m,
        BasketWeightKg = 90m,
        BurnerWeightKg = 25m,
        CylindersWeightKg = 60m,
        WindDirectionDeg = 270,
        Metar = "  EBBR 081650Z  ",
        Taf = "   ",
        FirstAidAndExtinguisher = ChecklistAnswer.Yes,
        WindLevels = [new WindLevelDto(100, 90, 5, 12), new WindLevelDto(300, 120, 9, 8)],
        Passengers = [new PassengerDto(" Alice ", 62, false, false, true), new PassengerDto("Bob", 80, true, false, false)]
    };

    [Test]
    public void Mapper_TrimsText_BlankBecomesNull_AndKeepsListOrder()
    {
        var f = Req().ApplyTo(new FlightPreparation());
        Assert.That(f.Title, Is.EqualTo("Weelde · avondvlucht"));
        Assert.That(f.Metar, Is.EqualTo("EBBR 081650Z"));
        Assert.That(f.Taf, Is.Null);
        Assert.That(f.Passengers.Select(p => p.Name), Is.EqualTo(new[] { "Alice", "Bob" }));
        Assert.That(f.WindLevels.Select(w => w.AltitudeM), Is.EqualTo(new[] { 100, 300 }));
    }

    [Test]
    public void Mapper_BlankTitleFallsBackToTheFlightDate()
    {
        var r = Req() with { Title = " " };
        Assert.That(r.ApplyTo(new FlightPreparation()).Title, Is.EqualTo("Flight 2026-08-08"));
    }

    [Test]
    public void Mapper_ApplyThenMapBack_RoundTripsTheFormOwnedFields()
    {
        var request = Req();
        var back = request.ApplyTo(new FlightPreparation()).MapToRequestDto();
        Assert.That(back.BalloonId, Is.EqualTo(request.BalloonId));
        Assert.That(back.WindSpeedKt, Is.EqualTo(6.5m));
        Assert.That((back.BasketWeightKg, back.BurnerWeightKg, back.CylindersWeightKg), Is.EqualTo((90m, 25m, 60m)));
        Assert.That(back.FirstAidAndExtinguisher, Is.EqualTo(ChecklistAnswer.Yes));
        Assert.That(back.Passengers.Select(p => p.Name), Is.EqualTo(new[] { "Alice", "Bob" }));
        Assert.That(back.Passengers[0].NeedsTransport, Is.True);
    }

    [Test]
    public void Mapper_ApplyingARequest_NeverTouchesColumnsTheFormDoesNotOwn()
    {
        var flownAt = new DateTime(2026, 8, 8, 20, 0, 0, DateTimeKind.Utc);
        var stored = new FlightPreparation
        {
            Status = FlightPreparationStatus.Flown, FlownAt = flownAt, OutcomeRemarks = "smooth",
            SimulationDurationMinutes = 90, TrajectoryJson = "{}", KmlTrackObjectKey = "k"
        };
        Req().ApplyTo(stored);
        Assert.That(stored.Status, Is.EqualTo(FlightPreparationStatus.Flown));
        Assert.That(stored.FlownAt, Is.EqualTo(flownAt));
        Assert.That(stored.OutcomeRemarks, Is.EqualTo("smooth"));
        Assert.That(stored.SimulationDurationMinutes, Is.EqualTo(90));
        Assert.That(stored.TrajectoryJson, Is.EqualTo("{}"));
        Assert.That(stored.KmlTrackObjectKey, Is.EqualTo("k"));
    }

    [Test]
    public void Mapper_CarriesPrecipitationBothWays_TrimmedAndBlankAsNull()
    {
        var stored = new FlightPreparation();
        (Req() with { Precipitation = "  light rain after 19:00 " }).ApplyTo(stored);
        Assert.That(stored.Precipitation, Is.EqualTo("light rain after 19:00"));
        Assert.That(stored.MapToRequestDto().Precipitation, Is.EqualTo("light rain after 19:00"));

        (Req() with { Precipitation = "   " }).ApplyTo(stored);
        Assert.That(stored.Precipitation, Is.Null);
    }

    [Test]
    public async Task Create_MakesTheCallerTheOwner_AndTheFlightPlanned()
    {
        var me = Guid.NewGuid();
        var repo = new Repo();
        var created = await CreateHandler(repo, me).Handle(new CreateFlightPreparationCommand(Req()), default);

        Assert.That(repo.Rows.Single().OwnerId, Is.EqualTo(me));
        Assert.That(created.Status, Is.EqualTo("Planned"));
        Assert.That(created.Id, Is.EqualTo(repo.Rows.Single().Id));
    }

    [Test]
    public async Task Update_KeepsOutcomeColumns_AndReplacesTheLists()
    {
        var me = Guid.NewGuid();
        var repo = new Repo();
        var stored = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = me, Status = FlightPreparationStatus.Flown, OutcomeRemarks = "smooth" });
        repo.Rows.Add(stored);

        var edited = Req() with { Passengers = [new PassengerDto("Carol", 55, false, false, false)] };
        var result = await new UpdateFlightPreparationCommandHandler(repo, new Access(repo), new Me(me), new RichTextSanitizer()).Handle(new UpdateFlightPreparationCommand(stored.Id, edited), default);

        Assert.That(result.Status, Is.EqualTo("Flown"));
        Assert.That(repo.Rows.Single().OutcomeRemarks, Is.EqualTo("smooth"));
        Assert.That(result.Details.Passengers.Select(p => p.Name), Is.EqualTo(new[] { "Carol" }));
    }

    [Test]
    public void Update_OfAnotherUsersFlight_IsForbidden_AndOfAMissingOne_NotFound()
    {
        var repo = new Repo();
        var theirs = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid() });
        repo.Rows.Add(theirs);
        var handler = new UpdateFlightPreparationCommandHandler(repo, new Access(repo), new Me(Guid.NewGuid()), new RichTextSanitizer());

        Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(new UpdateFlightPreparationCommand(theirs.Id, Req()), default));
        Assert.ThrowsAsync<NotFoundException>(() => handler.Handle(new UpdateFlightPreparationCommand(Guid.NewGuid(), Req()), default));
    }

    [Test]
    public async Task Update_ByAnAdmin_EditsSomeoneElsesFlight_OnTheOwnersBehalf()
    {
        var owner = Guid.NewGuid();
        var repo = new Repo();
        var stored = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = owner, Status = FlightPreparationStatus.Flown, OutcomeRemarks = "smooth" });
        repo.Rows.Add(stored);
        var admin = new Me(Guid.NewGuid(), admin: true);

        var result = await new UpdateFlightPreparationCommandHandler(repo, new Access(repo), admin, new RichTextSanitizer())
            .Handle(new UpdateFlightPreparationCommand(stored.Id, Req() with { Title = "Edited by admin" }), default);

        Assert.That(repo.LastUpdateAskedAs, Is.EqualTo(owner), "the owner-scoped repository is asked as the flight's owner");
        Assert.That(result.Status, Is.EqualTo("Flown"));
        Assert.That(repo.Rows.Single().OwnerId, Is.EqualTo(owner), "ownership never moves to the admin");
        Assert.That(repo.Rows.Single().Title, Is.EqualTo("Edited by admin"));
        Assert.That(repo.Rows.Single().OutcomeRemarks, Is.EqualTo("smooth"));
    }

    [Test]
    public async Task Get_ForTheForm_ReturnsTheOwnersFlight()
    {
        var me = Guid.NewGuid();
        var repo = new Repo();
        var mine = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = me });
        repo.Rows.Add(mine);

        var dto = await new GetFlightPreparationQueryHandler(repo, new Access(repo), new Me(me)).Handle(new GetFlightPreparationQuery(mine.Id), default);

        Assert.That(dto.Id, Is.EqualTo(mine.Id));
    }

    [Test]
    public async Task Get_ForTheForm_ByAnAdmin_ReturnsSomeoneElsesFlight()
    {
        var repo = new Repo();
        var theirs = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid() });
        repo.Rows.Add(theirs);

        var dto = await new GetFlightPreparationQueryHandler(repo, new Access(repo), new Me(Guid.NewGuid(), admin: true)).Handle(new GetFlightPreparationQuery(theirs.Id), default);

        Assert.That(dto.Id, Is.EqualTo(theirs.Id));
    }

    [Test]
    public void Get_ForTheForm_OfAnotherUsersFlight_IsForbidden_AndOfAMissingOne_NotFound()
    {
        var repo = new Repo();
        var theirs = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = Guid.NewGuid() });
        repo.Rows.Add(theirs);
        var handler = new GetFlightPreparationQueryHandler(repo, new Access(repo), new Me(Guid.NewGuid()));

        Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(new GetFlightPreparationQuery(theirs.Id), default));
        Assert.ThrowsAsync<NotFoundException>(() => handler.Handle(new GetFlightPreparationQuery(Guid.NewGuid()), default));
    }

    private const string Hostile = "<p>Hold on</p><script>alert(1)</script><img src=x onerror=alert(1)>";

    [Test]
    public async Task Create_StoresTheBriefingSanitised()
    {
        var repo = new Repo();
        await CreateHandler(repo, Guid.NewGuid())
            .Handle(new CreateFlightPreparationCommand(Req() with { PaxBriefingText = Hostile }), default);

        Assert.That(repo.Rows.Single().PaxBriefingText, Is.EqualTo("<p>Hold on</p>"));
    }

    [Test]
    public async Task Update_StoresTheBriefingSanitised_AndAnEmptyEditorBecomesNull()
    {
        var me = Guid.NewGuid();
        var repo = new Repo();
        var stored = Req().ApplyTo(new FlightPreparation { Id = Guid.NewGuid(), OwnerId = me });
        repo.Rows.Add(stored);
        var handler = new UpdateFlightPreparationCommandHandler(repo, new Access(repo), new Me(me), new RichTextSanitizer());

        var hostile = await handler.Handle(new UpdateFlightPreparationCommand(stored.Id, Req() with { PaxBriefingText = Hostile }), default);
        Assert.That(hostile.Details.PaxBriefingText, Is.EqualTo("<p>Hold on</p>"));

        var empty = await handler.Handle(new UpdateFlightPreparationCommand(stored.Id, Req() with { PaxBriefingText = "<p><br></p>" }), default);
        Assert.That(empty.Details.PaxBriefingText, Is.Null);
    }

    [Test]
    public void Validator_RejectsAnOversizedBriefing()
    {
        var v = new FlightPreparationRequestValidator();
        Assert.That(v.Validate(Req() with { PaxBriefingText = new string('x', FlightPreparationRequestValidator.MaxBriefingLength) }).IsValid, Is.True);
        Assert.That(v.Validate(Req() with { PaxBriefingText = new string('x', FlightPreparationRequestValidator.MaxBriefingLength + 1) }).IsValid, Is.False);
    }

    [Test]
    public void Validator_AcceptsAWholeFetchedMetarAndTaf_AndRefusesOnesThatCannotBeStored()
    {
        var v = new FlightPreparationRequestValidator();
        Assert.That(v.Validate(Req() with { Metar = new string('m', 1000), Taf = new string('t', 2000) }).IsValid, Is.True);
        Assert.That(v.Validate(Req() with { Metar = new string('m', 1001) }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { Taf = new string('t', 2001) }).IsValid, Is.False);
    }

    [Test]
    public void Validator_AcceptsAValidRequest()
    {
        Assert.That(new FlightPreparationRequestValidator().Validate(Req()).IsValid, Is.True);
    }

    [Test]
    public void Validator_RejectsOutOfRangeAndOversizedValues()
    {
        var v = new FlightPreparationRequestValidator();
        Assert.That(v.Validate(Req() with { WindDirectionDeg = 361 }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { WindSpeedKt = -1 }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { BalloonId = Guid.Empty }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { Title = new string('x', 201) }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { FirstAidAndExtinguisher = (ChecklistAnswer)9 }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { Passengers = [new PassengerDto("", 70, false, false, false)] }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { Passengers = [new PassengerDto("A", 0, false, false, false)] }).IsValid, Is.False);
        Assert.That(v.Validate(Req() with { Passengers = Enumerable.Range(0, 31).Select(i => new PassengerDto($"P{i}", 70, false, false, false)).ToList() }).IsValid, Is.False);
    }

    // ----- Snapshot-on-select (issue #60) -----

    private static CreateFlightPreparationCommandHandler CreateHandler(
        Repo repo, Guid me, Profiles? profiles = null, Balloons? balloons = null, OfpSettingsRows? ofp = null, bool admin = false) =>
        new(repo, new Me(me, admin), new RichTextSanitizer(), profiles ?? new Profiles(), BalloonServiceOver(balloons ?? new Balloons()), ofp ?? new OfpSettingsRows());

    private static BalloonService BalloonServiceOver(Balloons balloons) => new(balloons, new NoUsage(), NullLogger<BalloonService>.Instance);

    /// <summary>A request as an API client that sends no snapshot values at all would make it.</summary>
    private static FlightPreparationRequestDto BareReq(Guid balloonId) => Req() with
    {
        BalloonId = balloonId,
        EnvelopeWeightKg = null, BasketWeightKg = null, BurnerWeightKg = null, CylindersWeightKg = null,
        OfpOperatorName = null, OfpPicWeightKg = null
    };

    private static Balloon BalloonOf(Guid owner) => new()
    {
        Id = Guid.NewGuid(), OwnerId = owner, Registration = "OO-BXA", Type = "Cameron Z-105",
        EnvelopeWeightKg = 110m, BasketWeightKg = 75m, BurnerWeightKg = 28m, CylindersWeightKg = 66m
    };

    [Test]
    public async Task Create_CopiesOperatorNameAndPicWeight_FromTheCallersOwnProfile()
    {
        var (me, other) = (Guid.NewGuid(), Guid.NewGuid());
        var profiles = new Profiles();
        profiles.Rows.Add(new UserProfile { Id = Guid.NewGuid(), OwnerId = me, OperatorName = " Skyline Ballooning ", PicWeightKg = 82m });
        profiles.Rows.Add(new UserProfile { Id = Guid.NewGuid(), OwnerId = other, OperatorName = "Someone Else", PicWeightKg = 99m });
        var repo = new Repo();

        var created = await CreateHandler(repo, me, profiles).Handle(new CreateFlightPreparationCommand(BareReq(Guid.NewGuid())), default);

        Assert.That(created.Details.OfpOperatorName, Is.EqualTo("Skyline Ballooning"));
        Assert.That(created.Details.OfpPicWeightKg, Is.EqualTo(82m));
    }

    [Test]
    public async Task Create_KeepsOperatorValuesThePilotEdited_AndWorksWithoutAProfile()
    {
        var me = Guid.NewGuid();
        var profiles = new Profiles();
        profiles.Rows.Add(new UserProfile { Id = Guid.NewGuid(), OwnerId = me, OperatorName = "Skyline Ballooning", PicWeightKg = 82m });

        var edited = await CreateHandler(new Repo(), me, profiles)
            .Handle(new CreateFlightPreparationCommand(BareReq(Guid.NewGuid()) with { OfpOperatorName = "Charter Co", OfpPicWeightKg = 90m }), default);
        var noProfile = await CreateHandler(new Repo(), Guid.NewGuid())
            .Handle(new CreateFlightPreparationCommand(BareReq(Guid.NewGuid())), default);

        Assert.That((edited.Details.OfpOperatorName, edited.Details.OfpPicWeightKg), Is.EqualTo(("Charter Co", (decimal?)90m)));
        Assert.That((noProfile.Details.OfpOperatorName, noProfile.Details.OfpPicWeightKg), Is.EqualTo(((string?)null, (decimal?)null)));
    }

    [Test]
    public async Task Create_CopiesTheSelectedBalloonsWeights_OntoTheFlight()
    {
        var me = Guid.NewGuid();
        var balloons = new Balloons();
        var balloon = BalloonOf(me);
        balloons.Rows.Add(balloon);
        var repo = new Repo();

        await CreateHandler(repo, me, balloons: balloons).Handle(new CreateFlightPreparationCommand(BareReq(balloon.Id)), default);

        var f = repo.Rows.Single();
        Assert.That((f.EnvelopeWeightKg, f.BasketWeightKg, f.BurnerWeightKg, f.CylindersWeightKg), Is.EqualTo(((decimal?)110m, (decimal?)75m, (decimal?)28m, (decimal?)66m)));
    }

    [Test]
    public async Task Create_KeepsWeightsTheFormAlreadySnapshotted()
    {
        var me = Guid.NewGuid();
        var balloons = new Balloons();
        var balloon = BalloonOf(me);
        balloons.Rows.Add(balloon);
        var repo = new Repo();

        await CreateHandler(repo, me, balloons: balloons).Handle(new CreateFlightPreparationCommand(Req() with { BalloonId = balloon.Id, EnvelopeWeightKg = 100m }), default);

        var f = repo.Rows.Single();
        Assert.That((f.EnvelopeWeightKg, f.BasketWeightKg, f.BurnerWeightKg, f.CylindersWeightKg), Is.EqualTo(((decimal?)100m, (decimal?)90m, (decimal?)25m, (decimal?)60m)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Create_NeverSnapshotsAnotherUsersBalloon_EvenForAnAdmin(bool admin)
    {
        var (me, other) = (Guid.NewGuid(), Guid.NewGuid());
        var balloons = new Balloons();
        var theirs = BalloonOf(other);
        balloons.Rows.Add(theirs);
        var repo = new Repo();

        await CreateHandler(repo, me, balloons: balloons, admin: admin).Handle(new CreateFlightPreparationCommand(BareReq(theirs.Id)), default);

        var f = repo.Rows.Single();
        Assert.That(new[] { f.EnvelopeWeightKg, f.BasketWeightKg, f.BurnerWeightKg, f.CylindersWeightKg }, Is.All.Null, "user B's balloon weights never leak into user A's flight");
        Assert.That(f.OwnerId, Is.EqualTo(me));
    }

    [Test]
    public async Task EditingTheBalloonOrProfileAfterwards_NeverAltersAnExistingFlightsSnapshot()
    {
        var me = Guid.NewGuid();
        var balloons = new Balloons();
        var balloon = BalloonOf(me);
        balloons.Rows.Add(balloon);
        var profiles = new Profiles();
        var profile = new UserProfile { Id = Guid.NewGuid(), OwnerId = me, OperatorName = "Skyline Ballooning", PicWeightKg = 82m };
        profiles.Rows.Add(profile);
        var ofp = new OfpSettingsRows();
        var setting = new Nimbus.Domain.Entities.OfpSettings { Id = Guid.NewGuid(), OwnerId = me, EquipmentWeightPerPassengerKg = 7m };
        ofp.Rows.Add(setting);
        var repo = new Repo();
        var created = await CreateHandler(repo, me, profiles, balloons, ofp).Handle(new CreateFlightPreparationCommand(BareReq(balloon.Id)), default);

        // The pilot swaps the burner (edits the balloon through its own service), changes profile and OFP setting...
        var service = BalloonServiceOver(balloons);
        var edited = BalloonOf(me);
        edited.BurnerWeightKg = 35m;
        edited.EnvelopeWeightKg = 120m;
        Assert.That(await service.UpdateAsync(new Nimbus.Application.Common.Ownership.Caller(me, false), balloon.Id, edited), Is.EqualTo(Nimbus.Application.Common.Ownership.OwnedResult.Success));
        Assert.That(balloon.BurnerWeightKg, Is.EqualTo(35m), "the balloon itself did change");
        (profile.OperatorName, profile.PicWeightKg, setting.EquipmentWeightPerPassengerKg) = ("New Operator", 95m, 12m);

        // ...and then re-saves the old flight with the values the form loaded from it.
        var stored = repo.Rows.Single();
        await new UpdateFlightPreparationCommandHandler(repo, new Access(repo), new Me(me), new RichTextSanitizer())
            .Handle(new UpdateFlightPreparationCommand(stored.Id, stored.MapToRequestDto()), default);

        var after = repo.Rows.Single();
        Assert.That((after.EnvelopeWeightKg, after.BurnerWeightKg), Is.EqualTo(((decimal?)110m, (decimal?)28m)));
        Assert.That((after.OfpOperatorName, after.OfpPicWeightKg), Is.EqualTo(("Skyline Ballooning", (decimal?)82m)));
        Assert.That(after.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(7m));
        Assert.That(created.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(7m));
    }

    [Test]
    public async Task Create_SnapshotsTheCallersOwnOfpEquipmentWeight_OrTheDefault()
    {
        var (me, other) = (Guid.NewGuid(), Guid.NewGuid());
        var ofp = new OfpSettingsRows();
        ofp.Rows.Add(new Nimbus.Domain.Entities.OfpSettings { Id = Guid.NewGuid(), OwnerId = me, EquipmentWeightPerPassengerKg = 0m });
        ofp.Rows.Add(new Nimbus.Domain.Entities.OfpSettings { Id = Guid.NewGuid(), OwnerId = other, EquipmentWeightPerPassengerKg = 12m });

        var mine = await CreateHandler(new Repo(), me, ofp: ofp).Handle(new CreateFlightPreparationCommand(Req()), default);
        var noSetting = await CreateHandler(new Repo(), Guid.NewGuid(), ofp: ofp).Handle(new CreateFlightPreparationCommand(Req()), default);

        Assert.That(mine.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(0m), "0 kg is a valid setting, not 'missing'");
        Assert.That(noSetting.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(7m));
    }

    [Test]
    public void Mapper_ApplyingARequest_NeverTouchesTheEquipmentWeightSnapshot()
    {
        var stored = new FlightPreparation { OfpEquipmentWeightPerPassengerKg = 9m };
        Req().ApplyTo(stored);
        Assert.That(stored.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(9m));
    }

    private sealed class Profiles : IUserProfileRepository
    {
        public List<UserProfile> Rows { get; } = [];
        public Task<UserProfile?> GetByOwnerAsync(Guid ownerId, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(p => p.OwnerId == ownerId));
        public Task AddAsync(UserProfile entity, CancellationToken ct = default) { Rows.Add(entity); return Task.CompletedTask; }
        public Task UpdateAsync(UserProfile entity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class OfpSettingsRows : IOfpSettingsRepository
    {
        public List<Nimbus.Domain.Entities.OfpSettings> Rows { get; } = [];
        public Task<Nimbus.Domain.Entities.OfpSettings?> GetByOwnerAsync(Guid ownerId, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(p => p.OwnerId == ownerId));
        public Task AddAsync(Nimbus.Domain.Entities.OfpSettings entity, CancellationToken ct = default) { Rows.Add(entity); return Task.CompletedTask; }
        public Task UpdateAsync(Nimbus.Domain.Entities.OfpSettings entity, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveAsync(Nimbus.Domain.Entities.OfpSettings entity, CancellationToken ct = default) { Rows.Remove(entity); return Task.CompletedTask; }
    }

    /// <summary>Owner-agnostic like the real repository; the owner check lives in <see cref="BalloonService" />.</summary>
    private sealed class Balloons : IBalloonRepository
    {
        public List<Balloon> Rows { get; } = [];
        public Task<Balloon?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(b => b.Id == id));
        public Task<IReadOnlyList<Balloon>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Balloon>>(Rows);
        public Task<IReadOnlyList<Balloon>> ListByOwnerAsync(Guid ownerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Balloon>>(Rows.Where(b => b.OwnerId == ownerId).ToList());
        public Task AddAsync(Balloon entity, CancellationToken ct = default) { Rows.Add(entity); return Task.CompletedTask; }
        public Task UpdateAsync(Balloon entity, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveAsync(Balloon entity, CancellationToken ct = default) { Rows.Remove(entity); return Task.CompletedTask; }
        public Task<bool> RegistrationExistsAsync(Guid ownerId, string registration, Guid? excludingId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class NoUsage : IBalloonUsageReader
    {
        public Task<BalloonUsage> GetUsageAsync(Guid ownerId, Guid balloonId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Me(Guid id, bool admin = false) : ICurrentUserService
    {
        public Guid UserId => id;
        public bool IsAdmin => admin;
        public Task<User?> GetCurrentUserAsync() => Task.FromResult<User?>(null);
    }

    /// <summary>The access answer the real reader gives: the owner is the owner, everyone else may not edit.</summary>
    private sealed class Access(Repo repo) : IFlightDetailReader
    {
        public Task<FlightAccess> GetAccessAsync(Guid viewerId, bool isAdmin, Guid flightId, CancellationToken ct = default)
        {
            var flight = repo.Rows.FirstOrDefault(f => f.Id == flightId);
            return Task.FromResult(flight is null
                ? new FlightAccess(false, null)
                : new FlightAccess(true, flight.OwnerId == viewerId ? FlightViewerRole.Owner : isAdmin ? FlightViewerRole.Admin : null, flight.OwnerId));
        }

        public Task<FlightDetailResult> GetAsync(Guid viewerId, bool isAdmin, Guid flightId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Owner-scoped like the real repository: another user's flight behaves like a missing one.</summary>
    private sealed class Repo : IFlightPreparationRepository
    {
        public List<FlightPreparation> Rows { get; } = [];

        /// <summary>The owner id the last update was asked as.</summary>
        public Guid? LastUpdateAskedAs { get; private set; }

        public Task<FlightPreparation?> GetByIdAsync(Guid ownerId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(f => f.Id == id && f.OwnerId == ownerId));

        public Task AddAsync(FlightPreparation flight, CancellationToken ct = default)
        {
            flight.Id = Guid.NewGuid();
            Rows.Add(flight);
            return Task.CompletedTask;
        }

        public Task<bool> UpdateAsync(Guid ownerId, FlightPreparation flight, CancellationToken ct = default)
        {
            LastUpdateAskedAs = ownerId;
            return Task.FromResult(Rows.Any(f => f.Id == flight.Id && f.OwnerId == ownerId));
        }

        public Task<FlightDeletion?> DeleteAsync(Guid ownerId, Guid id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> SetTrajectoryJsonAsync(Guid ownerId, Guid id, string? trajectoryJson, CancellationToken ct = default) => Task.FromResult(false);

        public Task<bool> SetKmlTrackAsync(Guid ownerId, Guid id, string? objectKey, string? contentType, CancellationToken ct = default) => Task.FromResult(false);
    }
}
