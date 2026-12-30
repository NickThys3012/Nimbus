import type { TrajectoryDto, TrajectoryPointDto, TrajectorySimulationDto } from '../../core/api-client';

/** A trajectory reduced to what the map draws. The API types numbers as `number | string`, so everything is coerced once here. */
export interface DrawnTrajectory {
  altitudeFt: number;
  color: string;
  points: DrawnPoint[];
}

export interface DrawnPoint {
  lat: number;
  lng: number;
  altitudeFt: number;
  elapsedMinutes: number;
}

/** Why the map shows no tracks, or null when it has some to draw. */
export type EmptyReason = 'no-simulation' | 'no-wind' | 'all-failed' | null;

const HEX_COLOR = /^#[0-9a-fA-F]{6}$/;
const FALLBACK_COLOR = '#888888';

/** The colour if it is a plain #rrggbb, else a neutral grey: it ends up inside marker HTML, so nothing else may pass. */
export function safeColor(color: string | null | undefined): string {
  return color && HEX_COLOR.test(color) ? color : FALLBACK_COLOR;
}

export function toDrawn(t: TrajectoryDto): DrawnTrajectory {
  return {
    altitudeFt: Number(t.cruiseAltitudeFt),
    color: safeColor(t.color),
    points: t.points.map((p: TrajectoryPointDto) => ({
      lat: Number(p.latitude),
      lng: Number(p.longitude),
      altitudeFt: Number(p.altitudeFt),
      elapsedMinutes: Number(p.elapsedMinutes),
    })),
  };
}

/** The trajectories that have a path to draw (at least two points), in the API's order (lowest altitude first). */
export function drawable(simulation: TrajectorySimulationDto | null): DrawnTrajectory[] {
  return (simulation?.trajectories ?? []).map(toDrawn).filter((t) => t.points.length >= 2);
}

export function emptyReason(simulation: TrajectorySimulationDto | null): EmptyReason {
  if (!simulation) return 'no-simulation';
  if (drawable(simulation).length > 0) return null;
  return simulation.trajectories.some((t) => t.error) && Number(simulation.windHours) > 0 ? 'all-failed' : 'no-wind';
}

/** The altitudes whose simulation failed, for a note under the map. */
export function failedAltitudes(simulation: TrajectorySimulationDto | null): number[] {
  return (simulation?.trajectories ?? []).filter((t) => t.error).map((t) => Number(t.cruiseAltitudeFt));
}

/** South-west and north-east corners around every point, or null without points. */
export function boundsOf(trajectories: DrawnTrajectory[]): [[number, number], [number, number]] | null {
  const all = trajectories.flatMap((t) => t.points);
  if (all.length === 0) return null;
  const lats = all.map((p) => p.lat);
  const lngs = all.map((p) => p.lng);
  return [
    [Math.min(...lats), Math.min(...lngs)],
    [Math.max(...lats), Math.max(...lngs)],
  ];
}

/**
 * The point of a path closest to where the pointer is. Longitude is scaled by cos(latitude) so a degree east and a degree north
 * weigh the same at that latitude; good enough to pick the nearest of points a minute apart.
 */
export function nearestPoint(points: DrawnPoint[], lat: number, lng: number): DrawnPoint | null {
  if (points.length === 0) return null;
  const k = Math.cos((lat * Math.PI) / 180);
  let best = points[0];
  let bestD = Infinity;
  for (const p of points) {
    const dLat = p.lat - lat;
    const dLng = (p.lng - lng) * k;
    const d = dLat * dLat + dLng * dLng;
    if (d < bestD) {
      bestD = d;
      best = p;
    }
  }
  return best;
}

/** Tooltip text for a point: the altitude there and the time since launch, e.g. "1,480 ft · 23 min" or "1,500 ft · 1 h 05 min". */
export function pointLabel(p: DrawnPoint): string {
  const minutes = Math.round(p.elapsedMinutes);
  const time = minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${String(minutes % 60).padStart(2, '0')} min`;
  return `${Math.round(p.altitudeFt).toLocaleString('en-US')} ft · ${time}`;
}
