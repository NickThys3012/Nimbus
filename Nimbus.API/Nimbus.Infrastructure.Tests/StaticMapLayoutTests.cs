using Nimbus.Infrastructure.Maps;
namespace Nimbus.Infrastructure.Tests;

/// <summary>Issue #57: a padded box over every track, a zoom within bounds, a capped tile grid and a landscape image.</summary>
public class StaticMapLayoutTests
{
    private const int MinZoom = 5, MaxZoom = 14, MaxTiles = 24;

    private static StaticMapLayout Layout(params (double, double)[] points) =>
        StaticMapLayout.Compute(points, MinZoom, MaxZoom, MaxTiles) ?? throw new AssertionException("no layout");

    // A typical 90-minute flight from Kasterlee towards the north-east, about 25 km.
    private static readonly (double, double)[] Typical = [(51.2410, 4.9660), (51.30, 5.05), (51.36, 5.17), (51.39, 5.25)];

    [Test]
    public void TheZoomStaysWithinBounds_AndTheTileGridWithinTheCap()
    {
        foreach (var points in new[] { Typical, [(51.24, 4.97)], [(50.0, 3.0), (52.5, 6.0)], [(51.24, 4.97), (51.2401, 4.9702)] })
        {
            var layout = Layout(points);
            Assert.That(layout.Zoom, Is.InRange(MinZoom, MaxZoom));
            Assert.That(layout.Tiles, Has.Count.LessThanOrEqualTo(MaxTiles));
        }
    }

    [Test]
    public void TheHighestZoomThatFitsTheCap_IsChosen()
    {
        var layout = Layout(Typical);

        Assert.That(layout.Zoom, Is.LessThan(MaxZoom));
        Assert.That(StaticMapLayout.AtZoom(Typical, layout.Zoom + 1).Tiles, Has.Count.GreaterThan(MaxTiles));
    }

    [Test]
    public void ALongerFlight_GetsALowerZoom()
    {
        var longer = Layout((51.24, 4.97), (52.4, 6.9));

        Assert.That(longer.Zoom, Is.LessThan(Layout(Typical).Zoom));
    }

    [Test]
    public void AVeryShortFlight_GetsTheClosestZoom_AndAUsableImageSize()
    {
        var layout = Layout((51.24, 4.97), (51.2401, 4.9702));

        Assert.That(layout.Zoom, Is.EqualTo(MaxZoom));
        Assert.That(layout.Width, Is.GreaterThanOrEqualTo((int)StaticMapLayout.MinWidthPixels));
    }

    [Test]
    public void EveryPointLiesInsideTheImage_WithPaddingAround()
    {
        var points = new (double, double)[] { (51.24, 4.97), (51.30, 5.30), (51.10, 5.10), (51.45, 4.80) };
        var layout = Layout(points);

        foreach (var (lat, lon) in points)
        {
            var (x, y) = layout.ToImage(lat, lon);
            Assert.That(x, Is.InRange(StaticMapLayout.MinPaddingPixels - 1, layout.Width - StaticMapLayout.MinPaddingPixels + 1));
            Assert.That(y, Is.InRange(StaticMapLayout.MinPaddingPixels - 1, layout.Height - StaticMapLayout.MinPaddingPixels + 1));
        }
    }

    [Test]
    public void TheTilesCoverTheWholeImage()
    {
        var layout = Layout(Typical);
        var columns = layout.Tiles.Select(t => t.X).Distinct().Order().ToList();
        var rows = layout.Tiles.Select(t => t.Y).Distinct().Order().ToList();

        Assert.That(columns[0] * 256.0, Is.LessThanOrEqualTo(layout.Left));
        Assert.That((columns[^1] + 1) * 256.0, Is.GreaterThanOrEqualTo(layout.Left + layout.Width));
        Assert.That(rows[0] * 256.0, Is.LessThanOrEqualTo(layout.Top));
        Assert.That((rows[^1] + 1) * 256.0, Is.GreaterThanOrEqualTo(layout.Top + layout.Height));
        Assert.That(layout.Tiles, Has.Count.EqualTo(columns.Count * rows.Count));
    }

    // ---- Landscape, for an A4 page ----

    [Test]
    public void AFlightStraightNorth_IsWidenedToALandscapeImage_EquallyOnBothSides()
    {
        var points = new (double, double)[] { (51.00, 5.00), (51.20, 5.00), (51.45, 5.00) };
        var layout = Layout(points);

        Assert.That((double)layout.Width / layout.Height, Is.GreaterThanOrEqualTo(StaticMapLayout.MinAspectRatio - 0.01));
        var (x, _) = layout.ToImage(51.2, 5.0);
        Assert.That(x, Is.EqualTo(layout.Width / 2.0).Within(1), "the track sits in the middle: columns were added on both sides");

        var trackColumn = (int)Math.Floor(StaticMapLayout.WorldPixel(51.2, 5.0, layout.Zoom).X / 256);
        var columns = layout.Tiles.Select(t => t.X).Distinct().ToList();
        Assert.That(columns.Count(c => c < trackColumn), Is.GreaterThan(0));
        Assert.That(columns.Count(c => c > trackColumn), Is.GreaterThan(0));
        Assert.That(Math.Abs(columns.Count(c => c < trackColumn) - columns.Count(c => c > trackColumn)), Is.LessThanOrEqualTo(1));
    }

    [Test]
    public void AFlightStraightEast_IsNotAStrip()
    {
        var layout = Layout((51.2, 4.0), (51.2, 5.5));

        Assert.That((double)layout.Width / layout.Height, Is.LessThanOrEqualTo(StaticMapLayout.MaxAspectRatio + 0.01));
    }

    [Test]
    public void EveryImageIsLandscape()
    {
        foreach (var points in new[] { Typical, [(51.24, 4.97)], [(50.0, 5.0), (52.0, 5.0)], [(51.2, 4.0), (51.2, 5.5)] })
        {
            var layout = Layout(points);
            Assert.That((double)layout.Width / layout.Height, Is.InRange(StaticMapLayout.MinAspectRatio - 0.01, StaticMapLayout.MaxAspectRatio + 0.01));
        }
    }

    // ---- Limits ----

    [Test]
    public void AnAreaTooLargeForTheCapEvenAtTheWidestZoom_HasNoLayout()
    {
        Assert.That(StaticMapLayout.Compute([(51.2, 4.9), (51.2, 179.9)], MinZoom, MaxZoom, MaxTiles), Is.Null, "half the world");
        Assert.That(StaticMapLayout.Compute([(51.2, 4.9), (55.5, 12.0)], MinZoom, MaxZoom, 4), Is.Null, "a smaller cap");
        Assert.That(StaticMapLayout.Compute([], MinZoom, MaxZoom, MaxTiles), Is.Null, "no points");
    }

    [Test]
    public void ColumnsPastTheDateLineWrap_AndRowsBeyondTheMercatorLimitDoNotExist()
    {
        var layout = Layout(Typical);
        var n = layout.TilesAcross;

        Assert.That(layout.WrapColumn(-1), Is.EqualTo(n - 1));
        Assert.That(layout.WrapColumn(n), Is.EqualTo(0));
        Assert.That(layout.RowExists(-1), Is.False);
        Assert.That(layout.RowExists(n), Is.False);
        Assert.That(layout.RowExists(0), Is.True);
    }

    [Test]
    public void WebMercator_PlacesKnownPointsCorrectly()
    {
        Assert.That(StaticMapLayout.WorldPixel(0, 0, 0), Is.EqualTo((128.0, 128.0)));
        var (x, y) = StaticMapLayout.WorldPixel(51.2410, 4.9660, 10);
        Assert.That(Math.Floor(x / 256), Is.EqualTo(526), "OSM tile x of Kasterlee at z10");
        Assert.That(Math.Floor(y / 256), Is.EqualTo(341), "OSM tile y of Kasterlee at z10");
    }
}
