/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import { Injectable } from '@angular/core';
import type { Observable } from 'rxjs';
import type { SimulateTrajectoryRequestDto } from '../models/SimulateTrajectoryRequestDto';
import type { TrajectorySimulationDto } from '../models/TrajectorySimulationDto';
import { BaseHttpRequest } from '../core/BaseHttpRequest';
@Injectable({
    providedIn: 'root',
})
export class TrajectoryService {
    constructor(public readonly httpRequest: BaseHttpRequest) {}
    /**
     * @returns TrajectorySimulationDto OK
     * @throws ApiError
     */
    public postApiTrajectorySimulate({
        requestBody,
    }: {
        requestBody: SimulateTrajectoryRequestDto,
    }): Observable<TrajectorySimulationDto> {
        return this.httpRequest.request({
            method: 'POST',
            url: '/api/trajectory/simulate',
            body: requestBody,
            mediaType: 'application/json',
        });
    }
}
