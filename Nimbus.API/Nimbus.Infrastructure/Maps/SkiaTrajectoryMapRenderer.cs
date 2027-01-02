using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nimbus.Application.Common.Interfaces;
using SkiaSharp;
namespace Nimbus.Infrastructure.Maps;

/// <summary>
///     Draws trajectories on OpenStreetMap tiles with SkiaSharp, server side (issue #57). In order:
///     <list type="number">
///         <item>the base tiles, fetched through <see cref="IMapTileSource" /> (cached, policy-abiding) with bounded concurrency;</item>
///         <item>the tracks, each first as a soft dark shadow, then in its colour, so they stand out on any map background;</item>
///         <item>the colour legend, and the tile attribution the licence requires;</item>
///         <item>the launch and landing markers, on top of everything.</item>
///     </list>
///     A tile that cannot be fetched is left as a plain background; when no tile at all could be fetched, the render fails.
/// </summary>
public sealed class SkiaTrajectoryMapRenderer : ITrajectoryMapRenderer
{
    private static readonly SKColor Background = new(0xEE, 0xEB, 0xE4);
    private static readonly SKColor Ink = new(0x1F, 0x23, 0x28);
    private static readonly SKColor FallbackTrack = new(0x34, 0x98, 0xDB);

    private readonly IMapTileSource _tiles;
    private readonly TrajectoryMapOptions _options;
    private readonly ILogger<SkiaTrajectoryMapRenderer> _logger;

    public SkiaTrajectoryMapRenderer(IMapTileSource tiles, IOptions<TrajectoryMapOptions> options, ILogger<SkiaTrajectoryMapRenderer> logger)
    {
        _tiles = tiles;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    ///     Raise <see cref="DrawingVersion" /> whenever the drawing changes (colours, markers, legend, layout rules), so cached maps
    ///     drawn the old way are no longer served (issue #58).
    /// </summary>
    public const int DrawingVersion = 1;

    public string CacheFingerprint => string.Create(CultureInfo.InvariantCulture,
        $"skia-v{DrawingVersion};z{_options.MinZoom}-{_options.MaxZoom};t{_options.MaxTiles};{_options.Attribution}");

    public async Task<RenderedMap> RenderAsync(IReadOnlyList<MapTrack> tracks, CancellationToken ct = default)
    {
        var drawn = tracks.Where(t => t.Points.Count > 0).ToList();
        if (drawn.Count == 0) throw new MapRenderException("There is no track to draw.");

        var layout = StaticMapLayout.Compute([.. drawn.SelectMany(t => t.Points)], _options.MinZoom, _options.MaxZoom, _options.MaxTiles)
                     ?? throw new MapRenderException($"The flight covers too large an area for a map of at most {_options.MaxTiles} tiles.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.RenderTimeoutSeconds));
        var tiles = await FetchTilesAsync(layout, timeout.Token);
        try
        {
            if (tiles.IsEmpty) throw new MapRenderException("No map tile could be fetched.");

            var info = new SKImageInfo(layout.Width, layout.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var canvas = surface.Canvas;

            DrawTiles(canvas, layout, tiles);
            DrawTracks(canvas, layout, drawn);
            DrawLegend(canvas, drawn);
            DrawAttribution(canvas, layout);
            DrawMarkers(canvas, layout, drawn);

            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new MapRenderException("The map could not be encoded.");
            return new RenderedMap(png.ToArray(), layout.Width, layout.Height);
        }
        finally
        {
            foreach (var bitmap in tiles.Values) bitmap.Dispose();
        }
    }

    // ---- 1. Base tiles ----

    private async Task<ConcurrentDictionary<(int X, int Y), SKBitmap>> FetchTilesAsync(StaticMapLayout layout, CancellationToken ct)
    {
        var fetched = new ConcurrentDictionary<(int, int), SKBitmap>();
        var failed = 0;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = _options.MaxParallelTileFetches, CancellationToken = ct };

        await Parallel.ForEachAsync(layout.Tiles.Where(t => layout.RowExists(t.Y)), parallel, async (tile, token) =>
        {
            var result = await _tiles.GetTileAsync(layout.Zoom, layout.WrapColumn(tile.X), tile.Y, token);
            var bitmap = result is { IsSuccess: true, Value: { } t } ? TryDecode(t.Content) : null;
            if (bitmap is null) Interlocked.Increment(ref failed);
            else fetched[tile] = bitmap;
        });

        if (failed > 0)
            _logger.LogWarning("{Failed} of {Total} map tiles could not be fetched for the trajectory map; they are left blank.", failed, layout.Tiles.Count);
        return fetched;
    }

    private static void DrawTiles(SKCanvas canvas, StaticMapLayout layout, ConcurrentDictionary<(int X, int Y), SKBitmap> tiles)
    {
        canvas.Clear(Background);
        using var paint = new SKPaint();
        foreach (var ((x, y), bitmap) in tiles)
        {
            var dest = SKRect.Create(
                (float)(x * StaticMapLayout.TileSize - layout.Left), (float)(y * StaticMapLayout.TileSize - layout.Top),
                StaticMapLayout.TileSize, StaticMapLayout.TileSize);
            canvas.DrawBitmap(bitmap, dest, paint);
        }
    }

    // ---- 2. Tracks, with a shadow pass ----

    private static void DrawTracks(SKCanvas canvas, StaticMapLayout layout, IReadOnlyList<MapTrack> tracks)
    {
        var paths = tracks.Select(t => (Track: t, Path: PathOf(layout, t))).ToList();
        try
        {
            // Every shadow first, so no shadow darkens another track drawn earlier.
            using var shadow = Stroke(new SKColor(0, 0, 0, 0x70), 7.5f);
            shadow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f);
            foreach (var (_, path) in paths) canvas.DrawPath(path, shadow);

            foreach (var (track, path) in paths)
            {
                using var line = Stroke(ColorOf(track.Color), 3.5f);
                canvas.DrawPath(path, line);
            }
        }
        finally
        {
            foreach (var (_, path) in paths) path.Dispose();
        }
    }

    private static SKPath PathOf(StaticMapLayout layout, MapTrack track)
    {
        var path = new SKPath();
        for (var i = 0; i < track.Points.Count; i++)
        {
            var (x, y) = layout.ToImage(track.Points[i].Latitude, track.Points[i].Longitude);
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }
        return path;
    }

    // ---- 3. Legend and attribution ----

    private static void DrawLegend(SKCanvas canvas, IReadOnlyList<MapTrack> tracks)
    {
        using var font = new SKFont(SKTypeface.Default, 14);
        using var text = new SKPaint { Color = Ink, IsAntialias = true };
        const float margin = 12, padding = 10, swatch = 22, gap = 8, rowHeight = 20;

        var labels = tracks.Select(t => $"{t.AltitudeFt.ToString("N0", CultureInfo.InvariantCulture)} ft").ToList();
        var width = padding * 2 + swatch + gap + labels.Max(l => font.MeasureText(l));
        var height = padding * 2 + rowHeight * labels.Count - (rowHeight - 14);

        using (var box = new SKPaint { Color = SKColors.White.WithAlpha(0xE6), IsAntialias = true })
            canvas.DrawRoundRect(SKRect.Create(margin, margin, width, height), 6, 6, box);
        using (var border = Stroke(new SKColor(0, 0, 0, 0x30), 1))
            canvas.DrawRoundRect(SKRect.Create(margin, margin, width, height), 6, 6, border);

        for (var i = 0; i < tracks.Count; i++)
        {
            var mid = margin + padding + 7 + i * rowHeight;
            using var line = Stroke(ColorOf(tracks[i].Color), 4);
            canvas.DrawLine(margin + padding, mid, margin + padding + swatch, mid, line);
            canvas.DrawText(labels[i], margin + padding + swatch + gap, mid + 5, SKTextAlign.Left, font, text);
        }
    }

    private void DrawAttribution(SKCanvas canvas, StaticMapLayout layout)
    {
        using var font = new SKFont(SKTypeface.Default, 11);
        using var text = new SKPaint { Color = Ink.WithAlpha(0xCC), IsAntialias = true };
        var width = font.MeasureText(_options.Attribution) + 10;
        using (var box = new SKPaint { Color = SKColors.White.WithAlpha(0xCC) })
            canvas.DrawRect(SKRect.Create(layout.Width - width, layout.Height - 17, width, 17), box);
        canvas.DrawText(_options.Attribution, layout.Width - 5, layout.Height - 5, SKTextAlign.Right, font, text);
    }

    // ---- 4. Launch and landing markers ----

    private static void DrawMarkers(SKCanvas canvas, StaticMapLayout layout, IReadOnlyList<MapTrack> tracks)
    {
        using var ring = Stroke(SKColors.White, 2.5f);
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };

        // Landings first: where tracks end close together, the launch (usually elsewhere) is never hidden under them.
        foreach (var track in tracks)
        {
            var (x, y) = layout.ToImage(track.Points[^1].Latitude, track.Points[^1].Longitude);
            fill.Color = ColorOf(track.Color);
            canvas.DrawCircle(x, y, 7, fill);
            canvas.DrawCircle(x, y, 7, ring);
        }

        // All tracks of a simulation start at the same field: one launch marker per distinct point.
        foreach (var (lat, lon) in tracks.Select(t => t.Points[0]).Distinct())
        {
            var (x, y) = layout.ToImage(lat, lon);
            fill.Color = Ink;
            canvas.DrawCircle(x, y, 8, fill);
            canvas.DrawCircle(x, y, 8, ring);
        }
    }

    // ---- Helpers ----

    /// <summary>The tile's image, or null when its bytes are not an image Skia can read (Skia throws for those rather than answering null).</summary>
    private static SKBitmap? TryDecode(byte[] content)
    {
        try
        {
            return SKBitmap.Decode(content);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static SKPaint Stroke(SKColor color, float width) => new()
    {
        Color = color, StrokeWidth = width, IsAntialias = true, Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round
    };

    /// <summary>A palette colour (<c>#rrggbb</c>); anything else falls back to a neutral blue rather than failing the map.</summary>
    public static SKColor ColorOf(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && SKColor.TryParse(hex, out var color) ? color : FallbackTrack;
}

/// <summary>The trajectory map could not be drawn.</summary>
public sealed class MapRenderException(string message) : Exception(message);
