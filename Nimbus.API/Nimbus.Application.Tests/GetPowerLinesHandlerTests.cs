using Nimbus.Application.Common;
using Nimbus.Application.Common.Exceptions;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Maps.Queries.GetPowerLines;
namespace Nimbus.Application.Tests;

/// <summary>Issue #56: bad boxes are a 400, good ones are widened to the ~1 km grid, and the lines come back as GeoJSON.</summary>
public class GetPowerLinesHandlerTests
{
    private sealed class FakeSource(ProviderResult<IReadOnlyList<PowerLine>> result) : IPowerLineSource
    {
        public BoundingBox? Asked;

        public Task<ProviderResult<IReadOnlyList<PowerLine>>> GetAsync(BoundingBox area, CancellationToken ct = default)
        {
            Asked = area;
            return Task.FromResult(result);
        }
    }

    private static readonly PowerLine Line = new(23456789, [(51.40, 4.90), (51.45, 5.00)], [380, 150], "Doel - Mercator", "Elia");

    private static FakeSource Ok() => new(ProviderResult.Ok<IReadOnlyList<PowerLine>>([Line]));

    // ---- Bad boxes are a 400 ----

    [TestCase(51.6, 4.8, 51.3, 5.2, "North")]   // south above north
    [TestCase(51.3, 5.2, 51.6, 4.8, "East")]    // west east of east
    [TestCase(51.3, 4.8, 51.3, 5.2, "North")]   // no height
    [TestCase(-91, 4.8, 51.6, 5.2, "South")]
    [TestCase(51.3, 4.8, 91, 5.2, "North")]
    [TestCase(51.3, -181, 51.6, 5.2, "West")]
    [TestCase(51.3, 4.8, 51.6, 181, "East")]
    [TestCase(double.NaN, 4.8, 51.6, 5.2, "South")]
    [TestCase(50.0, 4.0, 53.5, 5.0, "Bbox")]   // 3.5 degrees high
    public void AnInvertedOutOfRangeOrOversizedBox_IsABadRequest_NamingTheProblem(double s, double w, double n, double e, string field)
    {
        var source = Ok();

        var ex = Assert.ThrowsAsync<BadRequestException>(() => new GetPowerLinesQueryHandler(source).Handle(new GetPowerLinesQuery(s, w, n, e), default));

        Assert.That(ex!.Errors.Keys, Does.Contain(field));
        Assert.That(source.Asked, Is.Null, "a bad box never reaches Overpass");
    }

    [Test]
    public void ABoxOfExactlyTheMaximumSize_IsAccepted()
    {
        Assert.That(PowerLineArea.Problems(new BoundingBox(50, 3, 53, 6)), Is.Empty);
    }

    // ---- The ~1 km grid ----

    [Test]
    public void TheBoxIsWidenedOutwardsToTheGrid()
    {
        var snapped = PowerLineArea.Snap(new BoundingBox(51.4012, 4.9501, 51.6599, 5.9001));

        Assert.That(snapped, Is.EqualTo(new BoundingBox(51.40, 4.95, 51.66, 5.91)));
    }

    [Test]
    public void ABoxAlreadyOnTheGrid_IsLeftAsItIs()
    {
        Assert.That(PowerLineArea.Snap(new BoundingBox(51.40, 4.95, 51.66, 5.90)), Is.EqualTo(new BoundingBox(51.40, 4.95, 51.66, 5.90)));
    }

    [Test]
    public void NearlyTheSameBoxes_ShareOneGridBox_SoOneCacheEntry()
    {
        var a = PowerLineArea.Snap(new BoundingBox(51.4012, 4.9501, 51.6599, 5.8999));
        var b = PowerLineArea.Snap(new BoundingBox(51.4049, 4.9533, 51.6551, 5.8951));

        Assert.That(b, Is.EqualTo(a));
    }

    [Test]
    public void SouthernAndWesternBoxes_AreWidenedOutwardsToo_AndStayInRange()
    {
        Assert.That(PowerLineArea.Snap(new BoundingBox(-33.8688, -74.0061, -33.8601, -73.9901)), Is.EqualTo(new BoundingBox(-33.87, -74.01, -33.86, -73.99)));
        Assert.That(PowerLineArea.Snap(new BoundingBox(89.995, 179.995, 90, 180)), Is.EqualTo(new BoundingBox(89.99, 179.99, 90, 180)));
    }

    // ---- The result ----

    [Test]
    public async Task ASnappedBoxIsAsked_AndTheLinesComeBackAsAGeoJsonFeatureCollection()
    {
        var source = Ok();

        var dto = await new GetPowerLinesQueryHandler(source).Handle(new GetPowerLinesQuery(51.3012, 4.8099, 51.5987, 5.1912), default);

        Assert.That(source.Asked, Is.EqualTo(new BoundingBox(51.30, 4.80, 51.60, 5.20)));
        Assert.That(dto.Type, Is.EqualTo("FeatureCollection"));
        Assert.That(dto.Bbox, Is.EqualTo(new[] { 4.80, 51.30, 5.20, 51.60 }), "GeoJSON order: west, south, east, north");

        var f = dto.Features.Single();
        Assert.That(f.Type, Is.EqualTo("Feature"));
        Assert.That(f.Id, Is.EqualTo("way/23456789"));
        Assert.That(f.Geometry.Type, Is.EqualTo("LineString"));
        Assert.That(f.Geometry.Coordinates, Is.EqualTo(new[] { new[] { 4.90, 51.40 }, new[] { 5.00, 51.45 } }), "GeoJSON positions are [longitude, latitude]");
        Assert.That(f.Properties.VoltageKv, Is.EqualTo(380));
        Assert.That(f.Properties.VoltagesKv, Is.EqualTo(new[] { 380, 150 }));
        Assert.That(f.Properties.Name, Is.EqualTo("Doel - Mercator"));
        Assert.That(f.Properties.Operator, Is.EqualTo("Elia"));
    }

    [Test]
    public async Task NoLinesInTheBox_IsAnEmptyCollection()
    {
        var dto = await new GetPowerLinesQueryHandler(new FakeSource(ProviderResult.Ok<IReadOnlyList<PowerLine>>([])))
            .Handle(new GetPowerLinesQuery(51.3, 4.8, 51.6, 5.2), default);

        Assert.That(dto.Features, Is.Empty);
    }

    [Test]
    public void AnOverpassFailure_IsProviderUnavailable_So502()
    {
        var handler = new GetPowerLinesQueryHandler(new FakeSource(ProviderResult.Fail<IReadOnlyList<PowerLine>>("Power lines: Overpass answered 429")));

        Assert.ThrowsAsync<ProviderUnavailableException>(() => handler.Handle(new GetPowerLinesQuery(51.3, 4.8, 51.6, 5.2), default));
    }
}
