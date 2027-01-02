/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
import type { FlightPreparationRequestDto } from './FlightPreparationRequestDto';
export type FlightPreparationDto = {
    id: string;
    status: string;
    updatedDate: string | null;
    details: FlightPreparationRequestDto;
    ofpEquipmentWeightPerPassengerKg: number | string;
};

