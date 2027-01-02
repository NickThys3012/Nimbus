import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { vi } from 'vitest';

import { MapTileLayers } from '../../core/maps/proxied-tile-layer';

import { PowerLinesService, type PowerLineCollectionDto, type TrajectoryDto, type TrajectorySimulationDto } from '../../core/api-client';
import { TrajectoryMap } from './trajectory-map';

const calls = vi.hoisted(() => ({
  map: vi.fn(),
  remove: vi.fn(),
  fitBounds: vi.fn(),
  polyline: vi.fn(),
  marker: vi.fn(),
  clearLayers: vi.fn(),
  tileLayer: vi.fn(),
  tooltip: vi.fn(),
  createPane: vi.fn(),
  geoJSON: vi.fn(),
  removeGeoJson: vi.fn(),
  handlers: [] as ((e: { latlng: { lat: number; lng: number } }) => void)[],
}));

vi.mock('leaflet', () => {
  const container = { current: null as unknown };
  const map = {
    remove: calls.remove,
    fitBounds: calls.fitBounds,
    getContainer: () => container.current,
    createPane: (name: string) => {
      calls.createPane(name);
      return { style: {} as Record<string, string> };
    },
  };
  const group = { addTo: () => group, clearLayers: calls.clearLayers };
  const api = {
    map: (el: unknown, opts: unknown) => {
      container.current = el;
      calls.map(el, opts);
      return map;
    },
    layerGroup: () => group,
    divIcon: (o: unknown) => o,
    polyline: (path: unknown, opts: unknown) => {
      calls.polyline(path, opts);
      const line = {
        addTo: () => line,
        bindTooltip: () => line,
        setTooltipContent: calls.tooltip,
        on: (_: string, fn: (e: { latlng: { lat: number; lng: number } }) => void) => {
          calls.handlers.push(fn);
          return line;
        },
      };
      return line;
    },
    geoJSON: (data: unknown, opts: unknown) => {
      calls.geoJSON(data, opts);
      const layer = { addTo: () => layer, remove: calls.removeGeoJson };
      return layer;
    },
    marker: (p: unknown, opts: unknown) => {
      calls.marker(p, opts);
      return { addTo: () => undefined };
    },
  };
  return { default: api };
});


// Tiles come through the API proxy (issue #55); that layer has its own spec, so here it is a stub.
const tileStub = {
  provide: MapTileLayers,
  useValue: {
    create: () => {
      calls.tileLayer();
      return { addTo: () => undefined };
    },
  },
};

// The power-line endpoint (issue #56): each test decides what it answers.
const powerApi = { getApiPowerLines: vi.fn() };
const powerStub = { provide: PowerLinesService, useValue: powerApi };

const lines: PowerLineCollectionDto = {
  type: 'FeatureCollection',
  bbox: [4.9, 51.35, 5.15, 51.51],
  features: [
    {
      type: 'Feature',
      id: 'way/1',
      geometry: { type: 'LineString', coordinates: [[4.95, 51.38], [5.05, 51.45]] },
      properties: { voltageKv: 380, voltagesKv: [380, 150], name: 'Doel - Mercator', operator: 'Elia' },
    },
  ],
};

function trajectory(ft: number, color: string, points: [number, number][], error: string | null = null): TrajectoryDto {
  return {
    cruiseAltitudeFt: ft, color, error, peakAltitudeFt: ft, cruiseReached: true, launchUtc: '2026-08-08T06:00:00Z',
    durationMinutes: 60, stepSeconds: 60, ascentRateMps: 2, descentRateMps: 1.5, ascentMinutes: 5, cruiseMinutes: 45, descentMinutes: 10,
    dataSource: 'Open-Meteo icon_seamless', generatedAtUtc: '2026-08-08T05:00:00Z',
    points: points.map(([latitude, longitude], i) => ({
      latitude, longitude, altitudeFt: 500 * i, elapsedMinutes: 10 * i, timeUtc: '2026-08-08T06:00:00Z', phase: 'cruise',
    })),
  };
}

function simulation(trajectories: TrajectoryDto[], windHours = 2): TrajectorySimulationDto {
  return {
    model: 'icon_seamless', dataSource: 'Open-Meteo icon_seamless', generatedAtUtc: '2026-08-08T05:00:00Z',
    providerAvailable: windHours > 0, windHours, trajectories,
    legend: trajectories.filter((t) => t.points.length > 0).map((t) => ({ altitudeFt: t.cruiseAltitudeFt, color: t.color })),
  };
}

const twoTracks = () =>
  simulation([
    trajectory(1500, '#2ecc71', [[51.4, 4.95], [51.41, 5.0], [51.42, 5.05]]),
    trajectory(2500, '#3498db', [[51.4, 4.95], [51.43, 5.02], [51.46, 5.1]]),
  ]);

@Component({
  imports: [TrajectoryMap],
  template: `<Nimbus-trajectory-map [simulation]="sim()"></Nimbus-trajectory-map>`,
})
class Host {
  sim = signal<TrajectorySimulationDto | null>(twoTracks());
}

describe('TrajectoryMap', () => {
  async function setup(sim: TrajectorySimulationDto | null = twoTracks()) {
    await TestBed.configureTestingModule({ imports: [Host], providers: [tileStub, powerStub] }).compileComponents();
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.sim.set(sim);
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r)); // lazy leaflet import
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  beforeEach(() => {
    vi.clearAllMocks();
    powerApi.getApiPowerLines.mockReturnValue(of(lines));
    calls.handlers.length = 0;
  });

  it('draws each trajectory as a coloured line with a launch and a landing marker', async () => {
    await setup();
    expect(calls.map).toHaveBeenCalledTimes(1);
    expect(calls.tileLayer).toHaveBeenCalledTimes(1);
    const visible = calls.polyline.mock.calls.filter(([, o]) => (o as { opacity: number }).opacity > 0);
    expect(visible.map(([, o]) => (o as { color: string }).color)).toEqual(['#2ecc71', '#3498db']);
    expect(calls.marker).toHaveBeenCalledTimes(4);
    expect(calls.marker.mock.calls.map(([, o]) => (o as { title: string }).title)).toEqual([
      'Launch', 'Landing at 1,500 ft cruise', 'Launch', 'Landing at 2,500 ft cruise',
    ]);
    expect(calls.marker.mock.calls[3][0]).toEqual([51.46, 5.1]);
  });

  it('fits the map around all trajectories', async () => {
    await setup();
    expect(calls.fitBounds).toHaveBeenCalledWith(
      [
        [51.4, 4.95],
        [51.46, 5.1],
      ],
      expect.objectContaining({ padding: [24, 24] }),
    );
  });

  it('shows the altitude and elapsed time of the nearest point on hover', async () => {
    await setup();
    calls.handlers[0]({ latlng: { lat: 51.411, lng: 5.001 } });
    expect(calls.tooltip).toHaveBeenLastCalledWith('500 ft · 10 min');
    calls.handlers[1]({ latlng: { lat: 51.46, lng: 5.1 } });
    expect(calls.tooltip).toHaveBeenLastCalledWith('1,000 ft · 20 min');
  });

  it('renders the legend from the API, with the data source', async () => {
    const { el } = await setup();
    const legend = el.querySelector('[data-testid="trajectory-legend"]')!;
    expect(legend.textContent).toContain('1,500 ft');
    expect(legend.textContent).toContain('2,500 ft');
    expect(legend.textContent).toContain('source: Open-Meteo icon_seamless');
    const dots = Array.from(legend.querySelectorAll<HTMLElement>('.alt-dot')).map((d) => d.style.background);
    expect(dots).toEqual(['rgb(46, 204, 113)', 'rgb(52, 152, 219)']);
  });

  it('notes a failed altitude while still drawing the others', async () => {
    const { el } = await setup(
      simulation([trajectory(1500, '#2ecc71', [[51.4, 4.95], [51.41, 5.0]]), trajectory(2500, '#3498db', [], 'failed')]),
    );
    expect(el.querySelector('[data-testid="trajectory-map"]')).toBeTruthy();
    expect(el.querySelector('[data-testid="trajectory-failed"]')?.textContent).toContain('2,500 ft');
  });

  it('redraws without rebuilding the map when a new simulation arrives', async () => {
    const { fixture } = await setup();
    fixture.componentInstance.sim.set(simulation([trajectory(3500, '#f1c40f', [[51.4, 4.95], [51.5, 5.3]])]));
    await fixture.whenStable();
    expect(calls.map).toHaveBeenCalledTimes(1);
    expect(calls.clearLayers).toHaveBeenCalledTimes(2);
    expect(calls.fitBounds).toHaveBeenLastCalledWith(
      [
        [51.4, 4.95],
        [51.5, 5.3],
      ],
      expect.anything(),
    );
  });

  it('shows a clear empty state before any simulation, without creating a map', async () => {
    const { el } = await setup(null);
    expect(el.querySelector('[data-testid="trajectory-map"]')).toBeNull();
    expect(el.querySelector('[data-testid="trajectory-map-empty"]')?.textContent).toContain('No simulation yet');
    expect(calls.map).not.toHaveBeenCalled();
  });

  it('explains a missing forecast', async () => {
    const { el } = await setup(simulation([trajectory(1500, '#2ecc71', [])], 0));
    expect(el.querySelector('[data-testid="trajectory-map-empty"]')?.textContent).toContain('No wind data');
  });

  it('explains when every altitude failed', async () => {
    const { el } = await setup(simulation([trajectory(1500, '#2ecc71', [], 'x'), trajectory(2500, '#3498db', [], 'x')]));
    expect(el.querySelector('[data-testid="trajectory-map-empty"]')?.textContent).toContain('1,500 ft, 2,500 ft');
  });

  it('removes the map when the simulation is cleared and when destroyed', async () => {
    const { fixture } = await setup();
    fixture.componentInstance.sim.set(null);
    await fixture.whenStable();
    expect(calls.remove).toHaveBeenCalledTimes(1);

    fixture.componentInstance.sim.set(twoTracks());
    await fixture.whenStable();
    fixture.destroy();
    expect(calls.remove).toHaveBeenCalledTimes(2);
  });

  describe('power-line overlay', () => {
    it('asks for the lines around all tracks, with about 5 km of margin', async () => {
      await setup();
      expect(powerApi.getApiPowerLines).toHaveBeenCalledTimes(1);
      const area = powerApi.getApiPowerLines.mock.calls[0][0];
      expect(area.south).toBeCloseTo(51.35);
      expect(area.west).toBeCloseTo(4.9);
      expect(area.north).toBeCloseTo(51.51);
      expect(area.east).toBeCloseTo(5.15);
    });

    it('draws them red and dotted, in a pane under the tracks', async () => {
      await setup();
      expect(calls.createPane).toHaveBeenCalledWith('nimbus-power-lines');
      const [data, opts] = calls.geoJSON.mock.calls.at(-1)!;
      expect(data).toBe(lines);
      expect(opts.pane).toBe('nimbus-power-lines');
      expect(opts.style()).toEqual(expect.objectContaining({ color: '#e74c3c', dashArray: '1 7' }));
    });

    it('labels a line with its voltages, name and operator on hover', async () => {
      await setup();
      const [, opts] = calls.geoJSON.mock.calls.at(-1)!;
      const bindTooltip = vi.fn();
      opts.onEachFeature(lines.features[0], { bindTooltip });
      expect(bindTooltip).toHaveBeenCalledWith('380 / 150 kV · Doel - Mercator · Elia', expect.anything());
    });

    it('can be toggled off and on from the legend, without fetching again', async () => {
      const { fixture, el } = await setup();
      const toggle = el.querySelector<HTMLButtonElement>('[data-testid="power-toggle"]')!;
      expect(toggle.getAttribute('aria-pressed')).toBe('true');

      toggle.click();
      await fixture.whenStable();
      expect(toggle.getAttribute('aria-pressed')).toBe('false');
      expect(toggle.textContent).toContain('off');
      expect(calls.removeGeoJson).toHaveBeenCalled();
      const drawn = calls.geoJSON.mock.calls.length;

      toggle.click();
      await fixture.whenStable();
      expect(calls.geoJSON.mock.calls.length).toBe(drawn + 1);
      expect(powerApi.getApiPowerLines).toHaveBeenCalledTimes(1);
    });

    it('can start switched off, and then asks nothing', async () => {
      await TestBed.configureTestingModule({ imports: [Host], providers: [tileStub, powerStub] }).compileComponents();
      TestBed.overrideComponent(Host, { set: { template: `<Nimbus-trajectory-map [simulation]="sim()" [powerLines]="false" />` } });
      const fixture = TestBed.createComponent(Host);
      await fixture.whenStable();
      await new Promise((r) => setTimeout(r));
      await fixture.whenStable();
      expect(powerApi.getApiPowerLines).not.toHaveBeenCalled();
      expect(calls.map).toHaveBeenCalledTimes(1);
    });

    it('says the overlay is unavailable when the service fails, and the tracks are still drawn', async () => {
      powerApi.getApiPowerLines.mockReturnValue(throwError(() => new Error('502')));
      const { el } = await setup();
      expect(el.querySelector('[data-testid="power-unavailable"]')).toBeTruthy();
      expect(el.querySelector('[data-testid="trajectory-map"]')).toBeTruthy();
      expect(calls.polyline).toHaveBeenCalled();
      expect(calls.geoJSON).not.toHaveBeenCalled();
    });

    it('does not fetch again for a new simulation over the same area', async () => {
      const { fixture } = await setup();
      fixture.componentInstance.sim.set(twoTracks());
      await fixture.whenStable();
      expect(powerApi.getApiPowerLines).toHaveBeenCalledTimes(1);
    });

    it('cancels a request still on its way when the area changes', async () => {
      const pending = new Subject<PowerLineCollectionDto>();
      powerApi.getApiPowerLines.mockReturnValueOnce(pending.asObservable());
      const { fixture } = await setup();
      fixture.componentInstance.sim.set(simulation([trajectory(3500, '#f1c40f', [[51.4, 4.95], [51.9, 5.6]])]));
      await fixture.whenStable();
      expect(pending.observed).toBe(false);
      expect(powerApi.getApiPowerLines).toHaveBeenCalledTimes(2);
    });

    it('does not ask for an area larger than the endpoint allows', async () => {
      const { el } = await setup(simulation([trajectory(1500, '#2ecc71', [[50.0, 3.0], [53.5, 5.0]])]));
      expect(powerApi.getApiPowerLines).not.toHaveBeenCalled();
      expect(el.querySelector('[data-testid="power-toggle"]')?.textContent).toContain('area too large');
    });
  });
});
