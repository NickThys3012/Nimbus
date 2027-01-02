/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import type { TrajectoryPointDto } from './TrajectoryPointDto';
export type TrajectoryDto = {
    cruiseAltitudeFt: number | string;
    color: string;
    error: string | null;
    peakAltitudeFt: number | string;
    cruiseReached: boolean;
    launchUtc: string;
    durationMinutes: number | string;
    stepSeconds: number | string;
    ascentRateMps: number | string;
    descentRateMps: number | string;
    ascentMinutes: number | string;
    cruiseMinutes: number | string;
    descentMinutes: number | string;
    dataSource: string;
    generatedAtUtc: string;
    points: Array<TrajectoryPointDto>;
};

