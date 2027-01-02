# Server-side trajectory map (issue #57)

The PDF dossier (issue #62) shows the trajectory map. It is drawn on the server with SkiaSharp, with no browser involved.

## Use

`ITrajectoryMapImageService` (Application, `Features/Trajectory/MapImage`):

- `RenderForFlightAsync(ownerId, flightId)` reads the simulation stored on the flight (`TrajectoryJson`).
- `RenderAsync(ownerId, flightId, simulation)` renders a simulation the caller already has.

Both return the image's bucket, key, size and dimensions; the PDF streams it from there. When storage could not be used the
image comes back in memory instead (`IsStored` false, the PNG in `Png`).

Both return **null instead of failing**. That happens when:
- the flight is not this owner's;
- it has no simulation, or the stored simulation cannot be read;
- no track is drawable;
- rendering fails (an area too large, no tiles, a timeout).

So a dossier export goes on without a map. Only the caller's own cancellation throws.

`TrajectoryJson` holds the `TrajectorySimulationDto` of the last simulation in the API's camelCase JSON. Read and write it only
through `TrajectoryJsonFormat` (the simulation autosave, issue #59, writes it).

## Cache (issue #58)

Rendered maps are cached in the `map-cache` bucket under `{ownerId}/trajectory-map-{sha256}.png` (`TrajectoryMapCacheKey`). The
hash covers:
- the renderer's `CacheFingerprint`: `SkiaTrajectoryMapRenderer.DrawingVersion` and the settings that shape the picture (zoom range,
  tile cap, attribution). **Raise `DrawingVersion` whenever the drawing changes**, so maps drawn the old way are no longer served;
- the simulation's `GeneratedAtUtc`, so a re-run simulation always gets a new key;
- every drawn track: altitude, colour and points.

The flow:
- **Hit:** only the PNG header is read, for the size. Nothing is rendered.
- **Miss**, or an unreadable cached object: render, store, return the stored image.
- **Cache unreachable:** render and return the image in memory. No write is attempted.
- **Write fails:** return the rendered image in memory.

Entries are per owner, so one owner's map is never served to another. `minio-init.sh` sets a lifecycle on `map-cache` that
expires objects after `MAP_CACHE_EXPIRY_DAYS` days (default 30), then removes the hidden versions and delete markers left behind
in the versioned bucket.

Every look-up increments `trajectory_map_cache_lookups_total{outcome="hit|miss|unavailable"}`. Hit rate:
`sum(rate(trajectory_map_cache_lookups_total{outcome="hit"}[1h])) / sum(rate(trajectory_map_cache_lookups_total[1h]))`.

## Layout (`StaticMapLayout`)

- **Box:** a box over every point of every drawable track, padded by 12 % of its extent, and by at least 48 px.
- **Zoom:** the highest zoom between `MinZoom` (5) and `MaxZoom` (14) whose tile grid stays within `MaxTiles` (24). If even the
  widest zoom needs more, for example a flight across the date line, there is no map.
- **Landscape, at least 1.414 : 1 (A4):** the PDF puts the map across an A4 page. A tall, narrow map (a flight straight north or
  south) would be shrunk to the page height and become unreadable, so the view is widened equally on both sides, which adds tile
  columns left and right.
- **Not a strip, at most 2.2 : 1:** height is added above and below.
- **Minimum width, 768 px:** a very short flight still gets a usable picture around it.
- **Image size:** about 800 to 1500 px wide with 24 tiles. That keeps OpenStreetMap's labels readable on paper; more tiles would
  print them too small.

## Drawing (`SkiaTrajectoryMapRenderer`)

1. **Base tiles,** through `IMapTileSource` (the cached, policy-abiding tile source of issue #55). They are fetched in parallel,
   at most `MaxParallelTileFetches` (4) at once. A tile that fails is left as a plain background; if no tile at all can be fetched,
   the render fails.
2. **Tracks:** first a soft dark shadow under every track, then each track in its palette colour, so they read on any background.
3. **Legend** of altitudes and colours (top left), and the attribution "© OpenStreetMap contributors" (bottom right).
4. **Markers:** the landings in each track's colour with a white ring, then the launch, dark with a white ring, on top.

A render taking longer than `RenderTimeoutSeconds` (20) is given up.

## Settings (`TrajectoryMap` section)

| Key | Default | Range |
|---|---|---|
| `MinZoom` / `MaxZoom` | 5 / 14 | 0–19, min ≤ max |
| `MaxTiles` | 24 | 4–64 |
| `MaxParallelTileFetches` | 4 | 1–8 |
| `RenderTimeoutSeconds` | 20 | 1–120 |
| `Attribution` | © OpenStreetMap contributors | required |
