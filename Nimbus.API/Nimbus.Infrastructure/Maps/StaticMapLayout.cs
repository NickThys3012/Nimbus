namespace Nimbus.Infrastructure.Maps;

/// <summary>
///     Where a static map looks and which tiles it needs (issue #57): a zoom level, a viewport in Web Mercator world pixels at that
///     zoom, and the tiles that cover it. Pure arithmetic, so every rule is tested without drawing anything.
/// </summary>
public sealed record StaticMapLayout(int Zoom, double Left, double Top, int Width, int Height, IReadOnlyList<(int X, int Y)> Tiles)
{
    public const int TileSize = 256;

    /// <summary>
    ///     The narrowest image, as width over height. The PDF puts the map across an A4 page, which has room for a landscape picture
    ///     only: a tall, narrow map (a flight straight north or south) would be shrunk to fit the height and become unreadable. So a
    ///     view narrower than this is widened, equally on both sides, which adds tile columns left and right of the flight. 1.414 is
    ///     the A4 landscape ratio (297 / 210).
    /// </summary>
    public const double MinAspectRatio = 1.414;

    /// <summary>The widest image: a flight straight east or west gets some height added, equally above and below, so it is not a strip.</summary>
    public const double MaxAspectRatio = 2.2;

    /// <summary>Space around the tracks, as a share of their extent, so no marker sits on the edge.</summary>
    public const double PaddingFraction = 0.12;

    /// <summary>The least space around the tracks, in pixels, for a very short flight.</summary>
    public const double MinPaddingPixels = 48;

    /// <summary>The least image width, in pixels: a short flight at the closest zoom still gets a usable picture around it.</summary>
    public const double MinWidthPixels = 3 * TileSize;

    /// <summary>The latitude limit of Web Mercator.</summary>
    public const double MaxLatitude = 85.05112878;

    /// <summary>
    ///     The layout for points, or null when they cannot be shown within <paramref name="maxTiles" /> even at
    ///     <paramref name="minZoom" /> (a flight across a continent, or across the date line).
    /// </summary>
    public static StaticMapLayout? Compute(IReadOnlyCollection<(double Latitude, double Longitude)> points, int minZoom, int maxZoom, int maxTiles)
    {
        if (points.Count == 0 || minZoom > maxZoom) return null;

        // The highest zoom whose tile grid fits the cap: the sharpest map that is still bounded.
        for (var z = maxZoom; z >= minZoom; z--)
        {
            var layout = AtZoom(points, z);
            if (layout.Tiles.Count <= maxTiles) return layout;
        }
        return null;
    }

    /// <summary>The layout at one zoom, before the tile cap is applied.</summary>
    public static StaticMapLayout AtZoom(IReadOnlyCollection<(double Latitude, double Longitude)> points, int zoom)
    {
        double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
        foreach (var (lat, lon) in points)
        {
            var (x, y) = WorldPixel(lat, lon, zoom);
            x0 = Math.Min(x0, x);
            x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y);
            y1 = Math.Max(y1, y);
        }

        // Padded box around the tracks.
        var pad = Math.Max(MinPaddingPixels, PaddingFraction * Math.Max(x1 - x0, y1 - y0));
        var cx = (x0 + x1) / 2;
        var cy = (y0 + y1) / 2;
        var w = x1 - x0 + 2 * pad;
        var h = y1 - y0 + 2 * pad;

        // Landscape, within limits; growth is always symmetric about the tracks' centre (see MinAspectRatio for why).
        if (w < MinAspectRatio * h) w = MinAspectRatio * h;
        if (w > MaxAspectRatio * h) h = w / MaxAspectRatio;
        if (w < MinWidthPixels)
        {
            h *= MinWidthPixels / w;
            w = MinWidthPixels;
        }

        var width = (int)Math.Ceiling(w);
        var height = (int)Math.Ceiling(h);
        var left = cx - width / 2.0;
        var top = cy - height / 2.0;

        var firstColumn = (int)Math.Floor(left / TileSize);
        var lastColumn = (int)Math.Floor((left + width - 1) / TileSize);
        var firstRow = (int)Math.Floor(top / TileSize);
        var lastRow = (int)Math.Floor((top + height - 1) / TileSize);

        var tiles = new List<(int, int)>();
        for (var row = firstRow; row <= lastRow; row++)
            for (var column = firstColumn; column <= lastColumn; column++)
                tiles.Add((column, row));

        return new StaticMapLayout(zoom, left, top, width, height, tiles);
    }

    /// <summary>A point's position in Web Mercator world pixels at <paramref name="zoom" />.</summary>
    public static (double X, double Y) WorldPixel(double latitude, double longitude, int zoom)
    {
        var size = TileSize * Math.Pow(2, zoom);
        var lat = Math.Clamp(latitude, -MaxLatitude, MaxLatitude) * Math.PI / 180;
        var x = (longitude + 180) / 360 * size;
        var y = (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * size;
        return (x, y);
    }

    /// <summary>A point's position in the image.</summary>
    public (float X, float Y) ToImage(double latitude, double longitude)
    {
        var (x, y) = WorldPixel(latitude, longitude, Zoom);
        return ((float)(x - Left), (float)(y - Top));
    }

    /// <summary>The number of tiles across the world at this zoom.</summary>
    public int TilesAcross => 1 << Zoom;

    /// <summary>A tile column as the tile server knows it: columns past the date line wrap around.</summary>
    public int WrapColumn(int column) => ((column % TilesAcross) + TilesAcross) % TilesAcross;

    /// <summary>Whether a tile row exists: rows above or below the Mercator limits are left blank.</summary>
    public bool RowExists(int row) => row >= 0 && row < TilesAcross;
}
