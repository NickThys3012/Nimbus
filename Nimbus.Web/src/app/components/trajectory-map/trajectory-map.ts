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
  linkedSignal,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import type { GeoJSON as GeoJsonLayer, LayerGroup, Map as LeafletMap } from 'leaflet';
import type { Subscription } from 'rxjs';

import { PowerLinesService, type PowerLineCollectionDto, type TrajectorySimulationDto } from '../../core/api-client';
import { MapTileLayers } from '../../core/maps/proxied-tile-layer';
import { EmptyState } from '../empty-state/empty-state';
import {
  boundsOf,
  drawable,
  emptyReason,
  failedAltitudes,
  nearestPoint,
  pointLabel,
  powerLineArea,
  powerLineLabel,
  safeColor,
  type DrawnTrajectory,
  type PowerLineArea,
} from './trajectory-geometry';

/** Where the power-line overlay stands: switched off, being fetched, drawn, failed, or not asked because the area is too large. */
export type PowerLineState = 'off' | 'loading' | 'ready' | 'unavailable' | 'too-large';

/** The mockup's power-line style: a red dotted line, under the tracks. Red is kept out of the trajectory palette for this (issue #54). */
export const POWER_LINE_COLOR = '#e74c3c';
const POWER_LINE_PANE = 'nimbus-power-lines';

/**
 * Interactive map of simulated trajectories (issue #55), reusable wherever a simulation is shown. Each trajectory is a polyline in
 * its palette colour with a launch and a landing marker; the map fits all of them on every new simulation; hovering a track shows
 * the altitude and time since launch at the nearest point. The legend under the map comes from the API, the same one the exported
 * image uses (issue #54). Tiles come through the API's same-origin proxy. Leaflet is loaded lazily, and its map is removed on
 * destroy so leaving the page leaks nothing. Without a simulation, or without any track to draw, an empty state says why.
 *
 * High-voltage power lines around the tracks are drawn as a hazard overlay (issue #56), under the tracks, and can be toggled off from
 * the legend. The overlay is best effort: when the power-line service fails the legend says so and the map works as before.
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
  /** Whether the power-line overlay starts switched on. The legend's toggle changes it from there. */
  readonly powerLines = input(true);

  protected readonly trajectories = computed(() => drawable(this.simulation()));
  protected readonly empty = computed(() => emptyReason(this.simulation()));
  protected readonly legend = computed(() =>
    (this.simulation()?.legend ?? []).map((l) => ({ label: `${Number(l.altitudeFt).toLocaleString('en-US')} ft`, color: safeColor(l.color) })),
  );
  protected readonly failed = computed(() => failedAltitudes(this.simulation()).map((ft) => `${ft.toLocaleString('en-US')} ft`).join(', '));

  protected readonly showPowerLines = linkedSignal(() => this.powerLines());
  protected readonly powerLineState = signal<PowerLineState>('off');
  private readonly powerArea = computed(() => powerLineArea(this.trajectories()), {
    // A new simulation with the same area must not refetch: compare the box, not the object.
    equal: (a, b) => JSON.stringify(a) === JSON.stringify(b),
  });

  private readonly container = viewChild<ElementRef<HTMLElement>>('map');
  private readonly tiles = inject(MapTileLayers);
  private readonly powerLinesApi = inject(PowerLinesService);
  private leaflet: typeof import('leaflet') | null = null;
  private map: LeafletMap | null = null;
  private tracks: LayerGroup | null = null;
  private powerLayer: GeoJsonLayer | null = null;
  private powerData: PowerLineCollectionDto | null = null;
  private powerDataFor: PowerLineArea | null = null;
  private powerRequest: Subscription | null = null;
  private destroyed = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.powerRequest?.unsubscribe();
      this.map?.remove();
      this.map = null;
      this.tracks = null;
      this.powerLayer = null;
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

    effect(() => {
      const area = this.powerArea();
      const show = this.showPowerLines();
      untracked(() => this.loadPowerLines(area, show));
    });
  }

  protected togglePowerLines(): void {
    this.showPowerLines.update((on) => !on);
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
      this.powerLayer = null;
      return;
    }

    if (!this.map || this.map.getContainer() !== el) {
      this.map?.remove();
      this.map = L.map(el, { zoomControl: true, attributionControl: true, scrollWheelZoom: false });
      this.tiles.create(L).addTo(this.map);
      // Below the default overlay pane (z-index 400), so the tracks are always drawn over the power lines.
      this.map.createPane(POWER_LINE_PANE).style.zIndex = '350';
      this.tracks = L.layerGroup().addTo(this.map);
      this.powerLayer = null;
    }

    this.tracks!.clearLayers();
    for (const t of trajectories) this.drawTrajectory(L, this.tracks!, t);

    const bounds = boundsOf(trajectories);
    if (bounds) this.map.fitBounds(bounds, { padding: [24, 24], maxZoom: 14 });
    this.drawPowerLines();
  }

  /** Fetches the power lines for the tracks' area once; a new area cancels a request still on its way. */
  private loadPowerLines(area: PowerLineArea | 'too-large' | null, show: boolean): void {
    if (!show) {
      this.powerRequest?.unsubscribe();
      this.powerLineState.set('off');
      this.drawPowerLines();
      return;
    }
    if (area === null) return;
    if (area === 'too-large') {
      this.powerRequest?.unsubscribe();
      this.powerData = null;
      this.powerLineState.set('too-large');
      this.drawPowerLines();
      return;
    }
    if (this.powerData && JSON.stringify(this.powerDataFor) === JSON.stringify(area)) {
      this.powerLineState.set('ready');
      this.drawPowerLines();
      return;
    }

    this.powerRequest?.unsubscribe();
    this.powerData = null;
    this.powerLineState.set('loading');
    this.drawPowerLines();
    this.powerRequest = this.powerLinesApi.getApiPowerLines(area).subscribe({
      next: (data) => {
        this.powerData = data;
        this.powerDataFor = area;
        this.powerLineState.set('ready');
        this.drawPowerLines();
      },
      // Best effort: the overlay is gone, the map is not.
      error: () => this.powerLineState.set('unavailable'),
    });
  }

  private drawPowerLines(): void {
    const L = this.leaflet;
    this.powerLayer?.remove();
    this.powerLayer = null;
    if (!L || !this.map || !this.powerData || !this.showPowerLines()) return;

    this.powerLayer = L.geoJSON(this.powerData as unknown as GeoJSON.FeatureCollection, {
      pane: POWER_LINE_PANE,
      style: () => ({ color: POWER_LINE_COLOR, weight: 2.5, opacity: 0.85, dashArray: '1 7', lineCap: 'round' }),
      onEachFeature: (feature, layer) => layer.bindTooltip(powerLineLabel(feature.properties ?? {}), { sticky: true, className: 'nimbus-track-tip' }),
    }).addTo(this.map);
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
