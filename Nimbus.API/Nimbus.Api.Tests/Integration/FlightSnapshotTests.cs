using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Nimbus.Contracts.DTOs.Features.Auth;
using Nimbus.Contracts.DTOs.Features.Balloons;
using Nimbus.Contracts.DTOs.Features.FlightPreparations;
using Nimbus.Contracts.DTOs.Features.OfpSettings;
using Nimbus.Contracts.DTOs.Features.Profile;
namespace Nimbus.Api.Tests.Integration;

/// <summary>
///     Issue #60: a flight snapshots its reference values (profile, balloon weights, OFP equipment weight) when it is
///     created, end to end against the real database. Editing the balloon, profile or OFP setting afterwards never
///     changes a stored flight, and nothing is ever snapshotted from another user's data.
/// </summary>
public class FlightSnapshotTests
{
    private const string Url = "/api/flight-preparations";
    private NimbusApiFactory _factory = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _factory = new NimbusApiFactory();
        await _factory.InitializeAsync();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _factory.DisposeAsync();

    private async Task<HttpClient> SignedInAsync()
    {
        var user = await _factory.CreateUserAsync();
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/authentication/login", new LoginRequestDto(user.Email, user.Password));
        res.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await res.Content.ReadFromJsonAsync<LoginResponseDto>())!.AccessToken);
        return client;
    }

    private static BalloonRequestDto Balloon(decimal burnerKg = 28m) => new("OO-BXA", "Cameron Z-105", 3000, 100, 110m, 75m, burnerKg, 66m);

    private static async Task<BalloonDto> CreateBalloonAsync(HttpClient c, BalloonRequestDto req)
    {
        var res = await c.PostAsJsonAsync("/api/balloons", req);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<BalloonDto>())!;
    }

    /// <summary>What a client that leaves every snapshot value to the server sends.</summary>
    private static FlightPreparationRequestDto Flight(Guid balloonId) => new()
    {
        BalloonId = balloonId,
        PilotId = Guid.NewGuid(),
        LaunchLocationId = Guid.NewGuid(),
        FlightDate = new DateOnly(2026, 8, 8),
        FlightTime = new TimeOnly(18, 45),
        Passengers = [new PassengerDto("Alice", 62m, false, false, false), new PassengerDto("Bob", 80m, false, false, false)]
    };

    private static async Task<FlightPreparationDto> CreateFlightAsync(HttpClient c, FlightPreparationRequestDto req)
    {
        var res = await c.PostAsJsonAsync(Url, req);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<FlightPreparationDto>())!;
    }

    private static async Task<FlightPreparationDto> GetFlightAsync(HttpClient c, Guid id)
    {
        var res = await c.GetAsync($"{Url}/{id}");
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<FlightPreparationDto>())!;
    }

    [Test]
    public async Task NewFlight_SnapshotsProfileBalloonAndOfpSetting()
    {
        var c = await SignedInAsync();
        (await c.PutAsJsonAsync("/api/profile", new ProfileRequestDto("Skyline Ballooning", 82m))).EnsureSuccessStatusCode();
        (await c.PutAsJsonAsync("/api/ofp-settings", new OfpSettingsRequestDto(9m))).EnsureSuccessStatusCode();
        var balloon = await CreateBalloonAsync(c, Balloon());

        var created = await CreateFlightAsync(c, Flight(balloon.Id));
        var d = (await GetFlightAsync(c, created.Id)).Details;

        Assert.That((d.OfpOperatorName, d.OfpPicWeightKg), Is.EqualTo(("Skyline Ballooning", (decimal?)82m)));
        Assert.That((d.EnvelopeWeightKg, d.BasketWeightKg, d.BurnerWeightKg, d.CylindersWeightKg),
            Is.EqualTo(((decimal?)110m, (decimal?)75m, (decimal?)28m, (decimal?)66m)));
        Assert.That(created.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(9m));
    }

    [Test]
    public async Task EditingTheBalloonProfileOrOfpSettingLater_NeverAltersAnExistingFlight()
    {
        var c = await SignedInAsync();
        (await c.PutAsJsonAsync("/api/profile", new ProfileRequestDto("Skyline Ballooning", 82m))).EnsureSuccessStatusCode();
        var balloon = await CreateBalloonAsync(c, Balloon());
        var created = await CreateFlightAsync(c, Flight(balloon.Id));

        // The pilot swaps the burner, changes their profile and their OFP setting.
        (await c.PutAsJsonAsync($"/api/balloons/{balloon.Id}", Balloon(burnerKg: 35m))).EnsureSuccessStatusCode();
        (await c.PutAsJsonAsync("/api/profile", new ProfileRequestDto("New Operator", 95m))).EnsureSuccessStatusCode();
        (await c.PutAsJsonAsync("/api/ofp-settings", new OfpSettingsRequestDto(12m))).EnsureSuccessStatusCode();

        var before = await GetFlightAsync(c, created.Id);
        // Re-saving the flight as the form loaded it re-snapshots nothing either.
        (await c.PutAsJsonAsync($"{Url}/{created.Id}", before.Details)).EnsureSuccessStatusCode();
        var after = await GetFlightAsync(c, created.Id);
        foreach (var d in new[] { before.Details, after.Details })
        {
            Assert.That(d.BurnerWeightKg, Is.EqualTo(28m), "the flight keeps the burner it was planned with");
            Assert.That((d.OfpOperatorName, d.OfpPicWeightKg), Is.EqualTo(("Skyline Ballooning", (decimal?)82m)));
        }

        Assert.That(after.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(7m), "created under the 7 kg default");
    }

    [Test]
    public async Task Detail_ShowsTheSnapshottedWeights_NotTheEditedBalloon()
    {
        var c = await SignedInAsync();
        var balloon = await CreateBalloonAsync(c, Balloon());
        var created = await CreateFlightAsync(c, Flight(balloon.Id));
        (await c.PutAsJsonAsync($"/api/balloons/{balloon.Id}", Balloon(burnerKg: 35m))).EnsureSuccessStatusCode();

        var res = await c.GetAsync($"{Url}/{created.Id}/detail");

        Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.OK), await res.Content.ReadAsStringAsync());
        var detail = (await res.Content.ReadFromJsonAsync<FlightDetailDto>())!;
        Assert.That(detail.Details.BurnerWeightKg, Is.EqualTo(28m));
        Assert.That(detail.Assessment.OfpTotalWeightKg - detail.Assessment.TotalWeightKg, Is.EqualTo(2 * 7m),
            "two passengers at the snapshotted 7 kg equipment weight");
        Assert.That(detail.Images, Is.Empty);
    }

    [Test]
    public async Task UserA_NeverSnapshotsUserBsBalloonProfileOrOfpSetting()
    {
        var a = await SignedInAsync();
        var b = await SignedInAsync();
        (await b.PutAsJsonAsync("/api/profile", new ProfileRequestDto("B's operator", 99m))).EnsureSuccessStatusCode();
        (await b.PutAsJsonAsync("/api/ofp-settings", new OfpSettingsRequestDto(15m))).EnsureSuccessStatusCode();
        var bsBalloon = await CreateBalloonAsync(b, Balloon());

        var created = await CreateFlightAsync(a, Flight(bsBalloon.Id));
        var d = created.Details;

        Assert.That(new[] { d.EnvelopeWeightKg, d.BasketWeightKg, d.BurnerWeightKg, d.CylindersWeightKg }, Is.All.Null);
        Assert.That((d.OfpOperatorName, d.OfpPicWeightKg), Is.EqualTo(((string?)null, (decimal?)null)));
        Assert.That(created.OfpEquipmentWeightPerPassengerKg, Is.EqualTo(7m));
        Assert.That((await b.GetAsync($"{Url}/{created.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "B cannot read A's flight");
    }
}
