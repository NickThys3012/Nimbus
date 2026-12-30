import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Coords, DoneCallback, TileLayer, TileLayerOptions } from 'leaflet';
import type { Subscription } from 'rxjs';

import { OpenAPI } from '../api-client';

/** OpenStreetMap's required attribution: shown on every map that uses these tiles. */
export const TILE_ATTRIBUTION = '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors';

/** The deepest zoom the tile proxy serves (the OSM standard tile server's limit). */
export const MAX_TILE_ZOOM = 19;

/** The same-origin tile proxy (issue #55). Never the tile server itself: the API adds the user agent and the cache. */
export function tileUrlTemplate(base = OpenAPI.BASE): string {
  return `${base}/api/map-tiles/{z}/{x}/{y}`;
}

type TileImage = HTMLImageElement & { nimbusRequest?: Subscription };

/**
 * A Leaflet tile layer that loads each tile through Angular's HttpClient instead of a bare `<img src>`, so the auth interceptor
 * adds the access token (it only lives in memory, there is no cookie an image request could carry). A tile becomes a short-lived
 * object URL, released as soon as the image has decoded; a tile scrolled away before it arrived has its request cancelled.
 */
export function createProxiedTileLayer(L: typeof import('leaflet'), http: HttpClient): TileLayer {
  // Leaflet's typings give extend() a no-argument constructor; the class it returns takes TileLayer's (url, options).
  const Proxied = L.TileLayer.extend({
    createTile(this: TileLayer, coords: Coords, done: DoneCallback): HTMLElement {
      const img = document.createElement('img') as TileImage;
      img.alt = '';
      img.setAttribute('role', 'presentation');
      img.nimbusRequest = http.get(this.getTileUrl(coords), { responseType: 'blob' }).subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          img.onload = () => {
            URL.revokeObjectURL(url);
            done(undefined, img);
          };
          img.onerror = () => {
            URL.revokeObjectURL(url);
            done(new Error('Map tile could not be decoded'), img);
          };
          img.src = url;
        },
        error: (e: unknown) => done(e instanceof Error ? e : new Error('Map tile could not be loaded'), img),
      });
      return img;
    },
  }) as unknown as new (url: string, options: TileLayerOptions) => TileLayer;

  const layer = new Proxied(tileUrlTemplate(), { maxZoom: MAX_TILE_ZOOM, attribution: TILE_ATTRIBUTION });
  layer.on('tileunload', (e) => (e as unknown as { tile: TileImage }).tile.nimbusRequest?.unsubscribe());
  return layer;
}

/** Makes the proxied tile layer for a map. Injectable so component tests can swap in a stub through TestBed. */
@Injectable({ providedIn: 'root' })
export class MapTileLayers {
  private readonly http = inject(HttpClient);

  create(L: typeof import('leaflet')): TileLayer {
    return createProxiedTileLayer(L, this.http);
  }
}
