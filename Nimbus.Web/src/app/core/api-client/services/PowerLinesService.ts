/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import { Injectable } from '@angular/core';
import type { Observable } from 'rxjs';
import type { PowerLineCollectionDto } from '../models/PowerLineCollectionDto';
import { BaseHttpRequest } from '../core/BaseHttpRequest';
@Injectable({
    providedIn: 'root',
})
export class PowerLinesService {
    constructor(public readonly httpRequest: BaseHttpRequest) {}
    /**
     * @returns PowerLineCollectionDto OK
     * @throws ApiError
     */
    public getApiPowerLines({
        south,
        west,
        north,
        east,
    }: {
        south?: number | string,
        west?: number | string,
        north?: number | string,
        east?: number | string,
    }): Observable<PowerLineCollectionDto> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/power-lines',
            query: {
                'south': south,
                'west': west,
                'north': north,
                'east': east,
            },
        });
    }
}
