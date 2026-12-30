import type { TrajectoryDto, TrajectorySimulationDto } from '../../core/api-client';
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
  toDrawn,
  type DrawnPoint,
  type DrawnTrajectory,
} from './trajectory-geometry';

function trajectory(ft: number, color: string, points: [number, number][], error: string | null = null): TrajectoryDto {
  return {
    cruiseAltitudeFt: ft,
    color,
    error,
    peakAltitudeFt: ft,
    cruiseReached: true,
    launchUtc: '2026-08-08T06:00:00Z',
    durationMinutes: 60,
    stepSeconds: 60,
    ascentRateMps: 2,
    descentRateMps: 1.5,
    ascentMinutes: 5,
    cruiseMinutes: 45,
    descentMinutes: 10,
    dataSource: 'Open-Meteo icon_seamless',
    generatedAtUtc: '2026-08-08T05:00:00Z',
    points: points.map(([lat, lng], i) => ({
      latitude: lat,
      longitude: lng,
      altitudeFt: i * 100,
      elapsedMinutes: i,
      timeUtc: '2026-08-08T06:00:00Z',
      phase: 'cruise',
    })),
  };
}

function simulation(trajectories: TrajectoryDto[], windHours = 2): TrajectorySimulationDto {
  return {
    model: 'icon_seamless',
    dataSource: 'Open-Meteo icon_seamless',
    generatedAtUtc: '2026-08-08T05:00:00Z',
    providerAvailable: windHours > 0,
    windHours,
    trajectories,
    legend: trajectories.filter((t) => t.points.length > 0).map((t) => ({ altitudeFt: t.cruiseAltitudeFt, color: t.color })),
  };
}

const track = (): [number, number][] => [
  [51.4, 4.95],
  [51.41, 5.0],
  [51.42, 5.05],
];

describe('trajectory geometry', () => {
  it('coerces the API numbers, which may arrive as strings', () => {
    const t = trajectory(1500, '#2ecc71', track());
    t.cruiseAltitudeFt = '1500';
    t.points[1].latitude = '51.41';
    const d = toDrawn(t);
    expect(d.altitudeFt).toBe(1500);
    expect(d.points[1].lat).toBe(51.41);
  });

  it('draws only trajectories with a path, keeping the API order', () => {
    const sim = simulation([trajectory(1500, '#2ecc71', track()), trajectory(2500, '#3498db', [], 'failed'), trajectory(3500, '#f1c40f', track())]);
    expect(drawable(sim).map((t) => t.altitudeFt)).toEqual([1500, 3500]);
    expect(drawable(null)).toEqual([]);
  });

  describe('empty state', () => {
    it('is "no simulation" before anything has run', () => {
      expect(emptyReason(null)).toBe('no-simulation');
    });

    it('is "no wind" when the forecast had nothing', () => {
      expect(emptyReason(simulation([trajectory(1500, '#2ecc71', [])], 0))).toBe('no-wind');
    });

    it('is "all failed" when there was wind but every altitude failed', () => {
      expect(emptyReason(simulation([trajectory(1500, '#2ecc71', [], 'boom'), trajectory(2500, '#3498db', [], 'boom')]))).toBe('all-failed');
    });

    it('is null as soon as one track can be drawn', () => {
      expect(emptyReason(simulation([trajectory(1500, '#2ecc71', [], 'boom'), trajectory(2500, '#3498db', track())]))).toBeNull();
    });
  });

  it('lists the failed altitudes', () => {
    expect(failedAltitudes(simulation([trajectory(1500, '#2ecc71', track()), trajectory(2500, '#3498db', [], 'boom')]))).toEqual([2500]);
  });

  it('fits a box around every point of every trajectory', () => {
    const a = toDrawn(trajectory(1500, '#2ecc71', [[51.4, 4.95], [51.5, 5.2]]));
    const b = toDrawn(trajectory(2500, '#3498db', [[51.3, 4.9], [51.45, 5.1]]));
    expect(boundsOf([a, b])).toEqual([
      [51.3, 4.9],
      [51.5, 5.2],
    ]);
    expect(boundsOf([])).toBeNull();
  });

  it('finds the point nearest to the pointer', () => {
    const points = toDrawn(trajectory(1500, '#2ecc71', track())).points;
    expect(nearestPoint(points, 51.411, 5.004)).toBe(points[1]);
    expect(nearestPoint(points, 51.43, 5.1)).toBe(points[2]);
    expect(nearestPoint([], 51, 5)).toBeNull();
  });

  it('labels a point with its altitude and time since launch', () => {
    const p = (altitudeFt: number, elapsedMinutes: number): DrawnPoint => ({ lat: 0, lng: 0, altitudeFt, elapsedMinutes });
    expect(pointLabel(p(1480.4, 23.2))).toBe('1,480 ft · 23 min');
    expect(pointLabel(p(1500, 65))).toBe('1,500 ft · 1 h 05 min');
    expect(pointLabel(p(0, 0))).toBe('0 ft · 0 min');
  });

  it('lets only a plain hex colour through, since it ends up in marker HTML', () => {
    expect(safeColor('#2ecc71')).toBe('#2ecc71');
    expect(safeColor('red;"><img src=x onerror=alert(1)>')).toBe('#888888');
    expect(safeColor('')).toBe('#888888');
    expect(toDrawn(trajectory(1500, 'javascript:alert(1)', track())).color).toBe('#888888');
  });
});

describe('power-line helpers (issue #56)', () => {
  const track = (points: [number, number][]): DrawnTrajectory => ({
    altitudeFt: 1500,
    color: '#2ecc71',
    points: points.map(([lat, lng]) => ({ lat, lng, altitudeFt: 0, elapsedMinutes: 0 })),
  });

  it('asks for the area around every track, with a margin', () => {
    const area = powerLineArea([track([[51.4, 4.95], [51.46, 5.1]]), track([[51.38, 4.97], [51.5, 5.2]])]);
    expect(area).toEqual({ south: expect.closeTo(51.33), west: expect.closeTo(4.9), north: expect.closeTo(51.55), east: expect.closeTo(5.25) });
  });

  it('has no area without tracks, and refuses one wider than the endpoint allows', () => {
    expect(powerLineArea([])).toBeNull();
    expect(powerLineArea([track([[50, 3], [52.96, 4]])])).toBe('too-large');
    expect(powerLineArea([track([[50, 3], [52.9, 4]])])).not.toBe('too-large');
  });

  it('stays inside the valid range near the poles and the date line', () => {
    expect(powerLineArea([track([[89.99, 179.99], [89.98, 179.98]])])).toEqual({ south: expect.closeTo(89.93), west: expect.closeTo(179.93), north: 90, east: 180 });
  });

  it('labels a line with its voltages, name and operator', () => {
    expect(powerLineLabel({ voltageKv: 380, voltagesKv: [380, '150'], name: 'Doel - Mercator', operator: 'Elia' })).toBe('380 / 150 kV · Doel - Mercator · Elia');
    expect(powerLineLabel({ voltageKv: 150, voltagesKv: [], name: null, operator: null })).toBe('150 kV');
    expect(powerLineLabel({})).toBe('High-voltage line');
  });
});
