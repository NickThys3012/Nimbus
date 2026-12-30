/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
export type SimulateTrajectoryRequestDto = {
    launchLatitude: number | string;
    launchLongitude: number | string;
    launchUtc: string;
    ascentRateMps: number | string;
    cruiseAltitudesFt: Array<number | string>;
    descentRateMps: number | string;
    durationMinutes: number | string;
    stepSeconds?: number | string;
    model?: string | null;
};

