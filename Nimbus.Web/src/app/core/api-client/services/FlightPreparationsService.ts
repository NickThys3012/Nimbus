/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import { Injectable } from '@angular/core';
import type { Observable } from 'rxjs';
import type { FlightDetailDto } from '../models/FlightDetailDto';
import type { FlightImageDto } from '../models/FlightImageDto';
import type { FlightListFilter } from '../models/FlightListFilter';
import type { FlightListPageDto } from '../models/FlightListPageDto';
import type { FlightListSort } from '../models/FlightListSort';
import type { FlightPreparationDto } from '../models/FlightPreparationDto';
import type { FlightPreparationRequestDto } from '../models/FlightPreparationRequestDto';
import type { FlightPreparationSection } from '../models/FlightPreparationSection';
import type { IFormFile } from '../models/IFormFile';
import type { ReorderFlightImagesRequest } from '../models/ReorderFlightImagesRequest';
import { BaseHttpRequest } from '../core/BaseHttpRequest';
@Injectable({
    providedIn: 'root',
})
export class FlightPreparationsService {
    constructor(public readonly httpRequest: BaseHttpRequest) {}
    /**
     * @returns FlightListPageDto OK
     * @throws ApiError
     */
    public getApiFlightPreparations({
        filter,
        sort,
        descending = true,
        page,
        pageSize,
    }: {
        filter?: FlightListFilter,
        sort?: FlightListSort,
        descending?: boolean,
        page?: number | string,
        pageSize?: number | string,
    }): Observable<FlightListPageDto> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/flight-preparations',
            query: {
                'filter': filter,
                'sort': sort,
                'descending': descending,
                'page': page,
                'pageSize': pageSize,
            },
        });
    }
    /**
     * @returns FlightPreparationDto OK
     * @throws ApiError
     */
    public postApiFlightPreparations({
        requestBody,
    }: {
        requestBody: FlightPreparationRequestDto,
    }): Observable<FlightPreparationDto> {
        return this.httpRequest.request({
            method: 'POST',
            url: '/api/flight-preparations',
            body: requestBody,
            mediaType: 'application/json',
        });
    }
    /**
     * @returns FlightPreparationDto OK
     * @throws ApiError
     */
    public getApiFlightPreparations1({
        id,
    }: {
        id: string,
    }): Observable<FlightPreparationDto> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/flight-preparations/{id}',
            path: {
                'id': id,
            },
        });
    }
    /**
     * @returns FlightPreparationDto OK
     * @throws ApiError
     */
    public putApiFlightPreparations({
        id,
        requestBody,
    }: {
        id: string,
        requestBody: FlightPreparationRequestDto,
    }): Observable<FlightPreparationDto> {
        return this.httpRequest.request({
            method: 'PUT',
            url: '/api/flight-preparations/{id}',
            path: {
                'id': id,
            },
            body: requestBody,
            mediaType: 'application/json',
        });
    }
    /**
     * @returns any OK
     * @throws ApiError
     */
    public deleteApiFlightPreparations({
        id,
    }: {
        id: string,
    }): Observable<any> {
        return this.httpRequest.request({
            method: 'DELETE',
            url: '/api/flight-preparations/{id}',
            path: {
                'id': id,
            },
        });
    }
    /**
     * @returns FlightDetailDto OK
     * @throws ApiError
     */
    public getApiFlightPreparationsDetail({
        id,
    }: {
        id: string,
    }): Observable<FlightDetailDto> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/flight-preparations/{id}/detail',
            path: {
                'id': id,
            },
        });
    }
    /**
     * @returns FlightImageDto OK
     * @throws ApiError
     */
    public postApiFlightPreparationsImages({
        id,
        formData,
    }: {
        id: string,
        formData: {
            File?: IFormFile;
            Section?: FlightPreparationSection;
        },
    }): Observable<FlightImageDto> {
        return this.httpRequest.request({
            method: 'POST',
            url: '/api/flight-preparations/{id}/images',
            path: {
                'id': id,
            },
            formData: formData,
            mediaType: 'application/x-www-form-urlencoded',
        });
    }
    /**
     * @returns FlightImageDto OK
     * @throws ApiError
     */
    public getApiFlightPreparationsImages({
        id,
    }: {
        id: string,
    }): Observable<Array<FlightImageDto>> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/flight-preparations/{id}/images',
            path: {
                'id': id,
            },
        });
    }
    /**
     * @returns any OK
     * @throws ApiError
     */
    public putApiFlightPreparationsImagesOrder({
        id,
        requestBody,
    }: {
        id: string,
        requestBody: ReorderFlightImagesRequest,
    }): Observable<any> {
        return this.httpRequest.request({
            method: 'PUT',
            url: '/api/flight-preparations/{id}/images/order',
            path: {
                'id': id,
            },
            body: requestBody,
            mediaType: 'application/json',
        });
    }
    /**
     * @returns any OK
     * @throws ApiError
     */
    public getApiFlightPreparationsImages1({
        id,
        imageId,
        thumbnail = false,
    }: {
        id: string,
        imageId: string,
        thumbnail?: boolean,
    }): Observable<any> {
        return this.httpRequest.request({
            method: 'GET',
            url: '/api/flight-preparations/{id}/images/{imageId}',
            path: {
                'id': id,
                'imageId': imageId,
            },
            query: {
                'thumbnail': thumbnail,
            },
        });
    }
    /**
     * @returns any OK
     * @throws ApiError
     */
    public deleteApiFlightPreparationsImages({
        id,
        imageId,
    }: {
        id: string,
        imageId: string,
    }): Observable<any> {
        return this.httpRequest.request({
            method: 'DELETE',
            url: '/api/flight-preparations/{id}/images/{imageId}',
            path: {
                'id': id,
                'imageId': imageId,
            },
        });
    }
}
