import { Result } from '../../domain/shared/result.js';
import { QuotaErrors } from '../../domain/usage/quota-errors.js';
import type { QuotaReservationRequest } from '../../domain/usage/quota-reservation-request.js';
import {
  emptyQuotaUsage,
  type QuotaReservationOutcome,
  type QuotaReservationStatus,
  type QuotaReserveDecision,
  type QuotaUsage,
} from '../../domain/usage/quota-usage.js';
import type { QuotaCounterRow, QuotaLedgerStore, QuotaReservationRow } from '../ports/quota-ledger-store.js';

/**
 * Libro de cuota de Communication, mismo contrato que BuildingBlocks.Quotas (.NET): reservar, confirmar con la
 * cantidad real, liberar, devolver una unidad confirmada y caducar. Idempotente por `operationId`. La invariante
 * «no superar el límite» la da el UPDATE condicional del store; nunca se lee antes para decidir.
 */
export class QuotaLedger {
  constructor(
    private readonly store: QuotaLedgerStore,
    private readonly clock: () => Date = () => new Date(),
  ) {}

  tryReserve(request: QuotaReservationRequest): Promise<Result<QuotaReservationOutcome>> {
    return this.store.transaction((s) => this.reserve(s, request));
  }

  commit(
    tenantId: string,
    key: string,
    operationId: string,
    actualAmount?: number,
  ): Promise<Result<QuotaUsage>> {
    return this.store.transaction((s) => this.commitOpen(s, tenantId, key, operationId, actualAmount));
  }

  release(tenantId: string, key: string, operationId: string): Promise<Result<QuotaUsage>> {
    return this.store.transaction((s) => this.releaseOpen(s, tenantId, key, operationId));
  }

  releaseUnit(tenantId: string, key: string, operationId: string): Promise<Result<QuotaUsage>> {
    return this.store.transaction((s) => this.releaseCommitted(s, tenantId, key, operationId));
  }

  /** Caduca las reservas vencidas (una por transacción) y devuelve el contador de cada una que cambió. */
  async expire(nowUtc: Date, batchSize = 100): Promise<QuotaUsage[]> {
    const changed: QuotaUsage[] = [];
    for (const reservation of await this.store.listDueReservations(nowUtc, batchSize)) {
      const usage = await this.store.transaction((s) => this.expireOne(s, reservation));
      if (usage) changed.push(usage);
    }
    return changed;
  }

  async getUsage(tenantId: string, key: string, periodKey: string): Promise<QuotaUsage> {
    return usageOf(await this.store.findCounter(tenantId, key, periodKey), tenantId, key, periodKey);
  }

  listLiveCounters(sinceUtc: Date): Promise<QuotaCounterRow[]> {
    return this.store.listLiveCounters(sinceUtc);
  }

  private async reserve(
    s: QuotaLedgerStore,
    request: QuotaReservationRequest,
  ): Promise<Result<QuotaReservationOutcome>> {
    const existing = await s.findReservation(request.tenantId, request.key, request.operationId);
    if (existing && !(await this.discardIfReopenable(s, existing))) return this.replay(s, existing, request);

    const inserted = await s.insertReservation({
      tenantId: request.tenantId,
      key: request.key,
      operationId: request.operationId,
      periodKey: request.periodKey,
      amount: request.amount,
      committedAmount: null,
      status: 'Reserved',
      expiresAtUtc: request.expiresAtUtc,
      createdAtUtc: this.clock(),
      closedAtUtc: null,
    });
    if (!inserted) {
      const winner = await s.findReservation(request.tenantId, request.key, request.operationId);
      return winner ? this.replay(s, winner, request) : this.reserve(s, request);
    }
    return this.reserveOnCounter(s, request);
  }

  // Cabe → reservado. No cabe: en Measure se reserva igual y se marca; en Enforce no queda nada.
  private async reserveOnCounter(
    s: QuotaLedgerStore,
    request: QuotaReservationRequest,
  ): Promise<Result<QuotaReservationOutcome>> {
    const { tenantId, key, periodKey, amount } = request;
    await s.ensureCounter(tenantId, key, periodKey, this.clock());
    if (await s.addReserved(tenantId, key, periodKey, amount, request.limit, this.clock())) {
      return this.outcome(s, request, 'Reserved', false);
    }
    if (request.mode === 'Measure') {
      await s.addReserved(tenantId, key, periodKey, amount, null, this.clock());
      return this.outcome(s, request, 'Reserved', true);
    }
    await s.deleteReservation(tenantId, key, request.operationId, false);
    return this.outcome(s, request, 'Exceeded', true);
  }

  private async replay(
    s: QuotaLedgerStore,
    existing: QuotaReservationRow,
    request: QuotaReservationRequest,
  ): Promise<Result<QuotaReservationOutcome>> {
    if (existing.amount !== request.amount || existing.periodKey !== request.periodKey) {
      return Result.fail(QuotaErrors.operationMismatch(request.key, request.operationId));
    }
    const usage = usageOf(
      await s.findCounter(request.tenantId, request.key, request.periodKey),
      request.tenantId,
      request.key,
      request.periodKey,
    );
    return Result.ok({
      decision: 'AlreadyReserved',
      usage,
      limit: request.limit,
      limitExceeded: false,
      reservationStatus: existing.status,
      isAllowed: true,
    });
  }

  private async outcome(
    s: QuotaLedgerStore,
    request: QuotaReservationRequest,
    decision: QuotaReserveDecision,
    limitExceeded: boolean,
  ): Promise<Result<QuotaReservationOutcome>> {
    const usage = usageOf(
      await s.findCounter(request.tenantId, request.key, request.periodKey),
      request.tenantId,
      request.key,
      request.periodKey,
    );
    return Result.ok({
      decision,
      usage,
      limit: request.limit,
      limitExceeded,
      reservationStatus: decision === 'Exceeded' ? null : 'Reserved',
      isAllowed: decision !== 'Exceeded',
    });
  }

  private async commitOpen(
    s: QuotaLedgerStore,
    tenantId: string,
    key: string,
    operationId: string,
    actualAmount: number | undefined,
  ): Promise<Result<QuotaUsage>> {
    const reservation = await s.findReservation(tenantId, key, operationId);
    if (!reservation) return Result.fail(QuotaErrors.reservationNotFound(key, operationId));
    if (reservation.status === 'Committed') return Result.ok(await this.usageOfReservation(s, reservation));
    if (reservation.status !== 'Reserved') return notOpen(reservation);

    const actual = actualAmount ?? reservation.amount;
    if (!Number.isInteger(actual) || actual < 0 || actual > reservation.amount) {
      return Result.fail(QuotaErrors.commitExceedsReservation(key, reservation.amount, actual));
    }
    // Otro proceso la cerró entre la lectura y la escritura: se relee y se decide con su estado.
    if (
      !(await s.closeReservation(tenantId, key, operationId, 'Reserved', 'Committed', actual, this.clock()))
    ) {
      return this.commitOpen(s, tenantId, key, operationId, actualAmount);
    }
    await s.settleReserved(tenantId, key, reservation.periodKey, reservation.amount, actual, this.clock());
    return Result.ok(await this.usageOfReservation(s, reservation));
  }

  private async releaseOpen(
    s: QuotaLedgerStore,
    tenantId: string,
    key: string,
    operationId: string,
  ): Promise<Result<QuotaUsage>> {
    const reservation = await s.findReservation(tenantId, key, operationId);
    if (!reservation) return Result.fail(QuotaErrors.reservationNotFound(key, operationId));
    if (reservation.status === 'Released' || reservation.status === 'Expired') {
      return Result.ok(await this.usageOfReservation(s, reservation));
    }
    if (reservation.status === 'Committed') return notOpen(reservation);

    if (!(await s.closeReservation(tenantId, key, operationId, 'Reserved', 'Released', null, this.clock()))) {
      return this.releaseOpen(s, tenantId, key, operationId);
    }
    await s.settleReserved(tenantId, key, reservation.periodKey, reservation.amount, 0, this.clock());
    return Result.ok(await this.usageOfReservation(s, reservation));
  }

  private async releaseCommitted(
    s: QuotaLedgerStore,
    tenantId: string,
    key: string,
    operationId: string,
  ): Promise<Result<QuotaUsage>> {
    const reservation = await s.findReservation(tenantId, key, operationId);
    if (!reservation) return Result.fail(QuotaErrors.reservationNotFound(key, operationId));
    if (reservation.status === 'Reserved') return notOpen(reservation);
    if (reservation.status !== 'Committed') return Result.ok(await this.usageOfReservation(s, reservation));

    if (
      !(await s.closeReservation(
        tenantId,
        key,
        operationId,
        'Committed',
        'Released',
        undefined,
        this.clock(),
      ))
    ) {
      return this.releaseCommitted(s, tenantId, key, operationId);
    }
    await s.returnUsed(
      tenantId,
      key,
      reservation.periodKey,
      reservation.committedAmount ?? reservation.amount,
      this.clock(),
    );
    return Result.ok(await this.usageOfReservation(s, reservation));
  }

  private async expireOne(s: QuotaLedgerStore, reservation: QuotaReservationRow): Promise<QuotaUsage | null> {
    const { tenantId, key, operationId, periodKey } = reservation;
    if (!(await s.closeReservation(tenantId, key, operationId, 'Reserved', 'Expired', null, this.clock())))
      return null;
    await s.settleReserved(tenantId, key, periodKey, reservation.amount, 0, this.clock());
    return this.usageOfReservation(s, reservation);
  }

  // Una reserva cerrada sin confirmar se borra para que la misma operación pueda reintentar.
  private async discardIfReopenable(s: QuotaLedgerStore, existing: QuotaReservationRow): Promise<boolean> {
    const reopenable =
      (existing.status === 'Released' || existing.status === 'Expired') && existing.committedAmount === null;
    return (
      reopenable && (await s.deleteReservation(existing.tenantId, existing.key, existing.operationId, true))
    );
  }

  private async usageOfReservation(
    s: QuotaLedgerStore,
    reservation: QuotaReservationRow,
  ): Promise<QuotaUsage> {
    const { tenantId, key, periodKey } = reservation;
    return usageOf(await s.findCounter(tenantId, key, periodKey), tenantId, key, periodKey);
  }
}

function usageOf(
  counter: QuotaCounterRow | null,
  tenantId: string,
  key: string,
  periodKey: string,
): QuotaUsage {
  if (!counter) return emptyQuotaUsage(tenantId, key, periodKey);
  return {
    tenantId,
    key,
    periodKey,
    used: counter.used,
    reserved: counter.reserved,
    sequence: counter.sequence,
    updatedAtUtc: counter.updatedAtUtc,
  };
}

function notOpen(reservation: QuotaReservationRow): Result<QuotaUsage> {
  const status: QuotaReservationStatus = reservation.status;
  return Result.fail(QuotaErrors.reservationNotOpen(reservation.key, reservation.operationId, status));
}
