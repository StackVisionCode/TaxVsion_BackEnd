import type { QuotaReservationStatus } from '../../domain/usage/quota-usage.js';

export interface QuotaReservationRow {
  readonly tenantId: string;
  readonly key: string;
  readonly operationId: string;
  readonly periodKey: string;
  readonly amount: number;
  committedAmount: number | null;
  status: QuotaReservationStatus;
  readonly expiresAtUtc: Date | null;
  readonly createdAtUtc: Date;
  closedAtUtc: Date | null;
}

export interface QuotaCounterRow {
  readonly tenantId: string;
  readonly key: string;
  readonly periodKey: string;
  used: number;
  reserved: number;
  sequence: number;
  updatedAtUtc: Date;
}

/**
 * Primitivas atómicas del libro sobre la base del servicio (tablas `QuotaCounters` y `QuotaReservations`). La
 * invariante «no superar el límite» la da `addReserved`: un UPDATE condicional (false = no cabe).
 */
export interface QuotaLedgerStore {
  /** Ejecuta `work` en una transacción; dentro de una ya abierta, se suma a ella. */
  transaction<T>(work: (store: QuotaLedgerStore) => Promise<T>): Promise<T>;
  findReservation(tenantId: string, key: string, operationId: string): Promise<QuotaReservationRow | null>;
  /** false = la misma operación ya tiene fila (carrera o repetición). */
  insertReservation(row: QuotaReservationRow): Promise<boolean>;
  /** Con `onlyReopenable`, solo borra una cerrada sin confirmar (liberada o caducada). */
  deleteReservation(
    tenantId: string,
    key: string,
    operationId: string,
    onlyReopenable: boolean,
  ): Promise<boolean>;
  ensureCounter(tenantId: string, key: string, periodKey: string, nowUtc: Date): Promise<void>;
  /** Suma a `Reserved` si `Used + Reserved + amount <= limit` (null = sin límite). */
  addReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    amount: number,
    limit: number | null,
    nowUtc: Date,
  ): Promise<boolean>;
  /** Pasa la reserva de `from` a `to` solo si sigue en `from`. `committedAmount` undefined = no se toca. */
  closeReservation(
    tenantId: string,
    key: string,
    operationId: string,
    from: QuotaReservationStatus,
    to: QuotaReservationStatus,
    committedAmount: number | null | undefined,
    nowUtc: Date,
  ): Promise<boolean>;
  /** Resta lo reservado (sin bajar de cero) y suma lo usado. */
  settleReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    reserved: number,
    usedIncrement: number,
    nowUtc: Date,
  ): Promise<void>;
  returnUsed(tenantId: string, key: string, periodKey: string, amount: number, nowUtc: Date): Promise<void>;
  findCounter(tenantId: string, key: string, periodKey: string): Promise<QuotaCounterRow | null>;
  listDueReservations(nowUtc: Date, batchSize: number): Promise<QuotaReservationRow[]>;
  /** Contadores vivos: concurrencia (`ongoing`) y los tocados desde `sinceUtc`. */
  listLiveCounters(sinceUtc: Date): Promise<QuotaCounterRow[]>;
}
