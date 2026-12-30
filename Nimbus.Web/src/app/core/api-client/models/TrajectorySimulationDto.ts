/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import type { TrajectoryDto } from './TrajectoryDto';
import type { TrajectoryLegendEntryDto } from './TrajectoryLegendEntryDto';
export type TrajectorySimulationDto = {
    model: string;
    dataSource: string;
    generatedAtUtc: string;
    providerAvailable: boolean;
    windHours: number | string;
    trajectories: Array<TrajectoryDto>;
    legend: Array<TrajectoryLegendEntryDto>;
};

