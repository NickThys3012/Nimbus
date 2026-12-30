import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import * as leaflet from 'leaflet';
import { vi } from 'vitest';

import { MAX_TILE_ZOOM, TILE_ATTRIBUTION, createProxiedTileLayer, tileUrlTemplate } from './proxied-tile-layer';

// Leaflet ships UMD only: depending on the bundler its API is the default export or the module itself.
const L = ((leaflet as unknown as { default?: typeof leaflet }).default ?? leaflet) as typeof leaflet;

describe('proxied tile layer', () => {
  let http: HttpTestingController;
  let layer: leaflet.TileLayer;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    layer = createProxiedTileLayer(L, TestBed.inject(HttpClient));
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:tile');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  });

  afterEach(() => {
    http.verify();
    vi.restoreAllMocks();
  });

  // createTile is what Leaflet calls per tile; getTileUrl needs the map's zoom, so it is given the coordinates directly here.
  function createTile(z: number, x: number, y: number, done: leaflet.DoneCallback) {
    vi.spyOn(layer, 'getTileUrl').mockReturnValue(tileUrlTemplate('').replace('{z}', `${z}`).replace('{x}', `${x}`).replace('{y}', `${y}`));
    return (layer as unknown as { createTile: (c: leaflet.Coords, d: leaflet.DoneCallback) => HTMLImageElement }).createTile(
      Object.assign(L.point(x, y), { z }) as leaflet.Coords,
      done,
    );
  }

  it('asks the same-origin proxy, never the tile server', () => {
    expect(tileUrlTemplate('')).toBe('/api/map-tiles/{z}/{x}/{y}');
    expect(tileUrlTemplate('http://localhost:5214')).toBe('http://localhost:5214/api/map-tiles/{z}/{x}/{y}');
    expect(tileUrlTemplate('')).not.toContain('openstreetmap');
  });

  it('credits OpenStreetMap and stops at the proxy\'s deepest zoom', () => {
    expect(layer.options.attribution).toBe(TILE_ATTRIBUTION);
    expect(layer.options.maxZoom).toBe(MAX_TILE_ZOOM);
  });

  it('loads a tile through HttpClient as a blob and shows it via an object URL', () => {
    const done = vi.fn();
    const img = createTile(12, 2104, 1366, done);

    const req = http.expectOne('/api/map-tiles/12/2104/1366');
    expect(req.request.responseType).toBe('blob');
    req.flush(new Blob([new Uint8Array([1, 2, 3])], { type: 'image/png' }));

    expect(img.src).toBe('blob:tile');
    img.onload!(new Event('load'));
    expect(done).toHaveBeenCalledWith(undefined, img);
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:tile');
  });

  it('reports a failed tile to Leaflet', () => {
    const done = vi.fn();
    const img = createTile(5, 16, 10, done);

    http.expectOne('/api/map-tiles/5/16/10').flush(new Blob(['down']), { status: 502, statusText: 'Bad Gateway' });

    expect(done).toHaveBeenCalledWith(expect.any(Error), img);
  });

  it('cancels the request of a tile scrolled away before it arrived', () => {
    const img = createTile(5, 16, 10, vi.fn());
    const req = http.expectOne('/api/map-tiles/5/16/10');

    layer.fire('tileunload', { tile: img });

    expect(req.cancelled).toBe(true);
  });
});
