/** Estado de una reserva del libro (mismos valores que BuildingBlocks.Quotas). */
export type QuotaReservationStatus = 'Reserved' | 'Committed' | 'Released' | 'Expired';

/** Respuesta de una reserva: `Exceeded` solo en Enforce; el servicio la traduce a su propio código. */
export type QuotaReserveDecision = 'Reserved' | 'AlreadyReserved' | 'Exceeded';

/**
 * Contador de una clave en un período. `sequence` sube con cada cambio: es la secuencia del resumen de uso.
 * `updatedAtUtc` null = el período no tiene fila todavía.
 */
export interface QuotaUsage {
  readonly tenantId: string;
  readonly key: string;
  readonly periodKey: string;
  readonly used: number;
  readonly reserved: number;
  readonly sequence: number;
  readonly updatedAtUtc: Date | null;
}

/** `limitExceeded`: se pasó del límite (denegado en Enforce o reservado igual en Measure). */
export interface QuotaReservationOutcome {
  readonly decision: QuotaReserveDecision;
  readonly usage: QuotaUsage;
  readonly limit: number | null;
  readonly limitExceeded: boolean;
  readonly reservationStatus: QuotaReservationStatus | null;
  readonly isAllowed: boolean;
}

export function emptyQuotaUsage(tenantId: string, key: string, periodKey: string): QuotaUsage {
  return { tenantId, key, periodKey, used: 0, reserved: 0, sequence: 0, updatedAtUtc: null };
}

/** Lo usado más lo reservado: lo que cuenta contra el límite. */
export function consumedOf(usage: QuotaUsage): number {
  return usage.used + usage.reserved;
}

/** Lo que queda bajo el límite; null si es ilimitado. */
export function remainingOf(usage: QuotaUsage, limit: number | null): number | null {
  return limit === null ? null : Math.max(0, limit - consumedOf(usage));
}
