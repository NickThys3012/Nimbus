import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  viewChild,
} from '@angular/core';
import type { LayerGroup, Map as LeafletMap } from 'leaflet';

import type { TrajectorySimulationDto } from '../../core/api-client';
import { MapTileLayers } from '../../core/maps/proxied-tile-layer';
import { EmptyState } from '../empty-state/empty-state';
import {
  boundsOf,
  drawable,
  emptyReason,
  failedAltitudes,
  nearestPoint,
  pointLabel,
  safeColor,
  type DrawnTrajectory,
} from './trajectory-geometry';

/**
 * Interactive map of simulated trajectories (issue #55), reusable wherever a simulation is shown. Each trajectory is a polyline in
 * its palette colour with a launch and a landing marker; the map fits all of them on every new simulation; hovering a track shows
 * the altitude and time since launch at the nearest point. The legend under the map comes from the API, the same one the exported
 * image uses (issue #54). Tiles come through the API's same-origin proxy. Leaflet is loaded lazily, and its map is removed on
 * destroy so leaving the page leaks nothing. Without a simulation, or without any track to draw, an empty state says why.
 */
@Component({
  selector: 'Nimbus-trajectory-map',
  imports: [EmptyState],
  templateUrl: './trajectory-map.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './trajectory-map.css',
})
export class TrajectoryMap {
  readonly simulation = input<TrajectorySimulationDto | null>(null);

  protected readonly trajectories = computed(() => drawable(this.simulation()));
  protected readonly empty = computed(() => emptyReason(this.simulation()));
  protected readonly legend = computed(() =>
    (this.simulation()?.legend ?? []).map((l) => ({ label: `${Number(l.altitudeFt).toLocaleString("en-US")} ft`, color: safeColor(l.color) })),
  );
  protected readonly failed = computed(() => failedAltitudes(this.simulation()).map((ft) => `${ft.toLocaleString('en-US')} ft`).join(', '));

  private readonly container = viewChild<ElementRef<HTMLElement>>('map');
  private readonly tiles = inject(MapTileLayers);
  private leaflet: typeof import('leaflet') | null = null;
  private map: LeafletMap | null = null;
  private tracks: LayerGroup | null = null;
  private destroyed = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.map?.remove();
      this.map = null;
      this.tracks = null;
    });

    afterNextRender(async () => {
      const mod = await import('leaflet');
      // Leaflet ships UMD only: the production bundle exposes its API as the default export, the dev server as named exports.
      this.leaflet = (mod as { default?: typeof import('leaflet') }).default ?? mod;
      this.render();
    });

    effect(() => {
      this.trajectories();
      this.container();
      this.render();
    });
  }

  private render(): void {
    const L = this.leaflet;
    const el = this.container()?.nativeElement;
    const trajectories = this.trajectories();
    if (this.destroyed || !L) return;

    if (!el || trajectories.length === 0) {
      this.map?.remove();
      this.map = null;
      this.tracks = null;
      return;
    }

    if (!this.map || this.map.getContainer() !== el) {
      this.map?.remove();
      this.map = L.map(el, { zoomControl: true, attributionControl: true, scrollWheelZoom: false });
      this.tiles.create(L).addTo(this.map);
      this.tracks = L.layerGroup().addTo(this.map);
    }

    this.tracks!.clearLayers();
    for (const t of trajectories) this.drawTrajectory(L, this.tracks!, t);

    const bounds = boundsOf(trajectories);
    if (bounds) this.map.fitBounds(bounds, { padding: [24, 24], maxZoom: 14 });
  }

  private drawTrajectory(L: typeof import('leaflet'), group: LayerGroup, t: DrawnTrajectory): void {
    const path = t.points.map((p) => [p.lat, p.lng] as [number, number]);
    const first = t.points[0];
    const last = t.points[t.points.length - 1];

    L.polyline(path, { color: t.color, weight: 3, opacity: 0.95, interactive: false }).addTo(group);

    // A wide, invisible twin catches the pointer, so the 3-pixel line is easy to hover.
    const hover = L.polyline(path, { color: t.color, weight: 16, opacity: 0, className: 'nimbus-track-hit' })
      .bindTooltip('', { sticky: true, direction: 'top', className: 'nimbus-track-tip' })
      .addTo(group);
    hover.on('mousemove', (e) => {
      const p = nearestPoint(t.points, e.latlng.lat, e.latlng.lng);
      if (p) hover.setTooltipContent(pointLabel(p));
    });

    L.marker([first.lat, first.lng], {
      icon: L.divIcon({ className: 'nimbus-launch', iconSize: [14, 14], iconAnchor: [7, 7] }),
      title: 'Launch',
      keyboard: false,
    }).addTo(group);
    L.marker([last.lat, last.lng], {
      icon: L.divIcon({ className: 'nimbus-landing', html: `<span style="background:${t.color}"></span>`, iconSize: [14, 14], iconAnchor: [7, 7] }),
      title: `Landing at ${t.altitudeFt.toLocaleString('en-US')} ft cruise`,
      keyboard: false,
    }).addTo(group);
  }
}
