/* generated using openapi-typescript-codegen -- do not edit */
/* istanbul ignore file */
/* tslint:disable */
/* eslint-disable */
export type FlightAssessmentRequestDto = {
    envelopeWeightKg: number | string;
    basketWeightKg: number | string;
    burnerWeightKg: number | string;
    cylindersWeightKg: number | string;
    pilotWeightKg: number | string;
    passengerWeightsKg: Array<number | string>;
    totalLiftKg: number | string;
    windSpeedKt: number | string | null;
    visibilityKm: number | string | null;
    capeJPerKg: number | string | null;
    equipmentWeightPerPassengerKg?: number | string | null;
};

