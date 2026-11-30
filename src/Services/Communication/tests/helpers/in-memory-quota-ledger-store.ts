import type {
  QuotaCounterRow,
  QuotaLedgerStore,
  QuotaReservationRow,
} from '../../src/application/ports/quota-ledger-store.js';
import type { QuotaReservationStatus } from '../../src/domain/usage/quota-usage.js';

/** Libro en memoria con la misma semántica que el de SQL Server: cada primitiva es atómica. */
export class InMemoryQuotaLedgerStore implements QuotaLedgerStore {
  readonly counters = new Map<string, QuotaCounterRow>();
  readonly reservations = new Map<string, QuotaReservationRow>();

  async transaction<T>(work: (store: QuotaLedgerStore) => Promise<T>): Promise<T> {
    return work(this);
  }

  async findReservation(
    tenantId: string,
    key: string,
    operationId: string,
  ): Promise<QuotaReservationRow | null> {
    const row = this.reservations.get(id(tenantId, key, operationId));
    return row ? { ...row } : null;
  }

  async insertReservation(row: QuotaReservationRow): Promise<boolean> {
    const rowId = id(row.tenantId, row.key, row.operationId);
    if (this.reservations.has(rowId)) return false;
    this.reservations.set(rowId, { ...row });
    return true;
  }

  async deleteReservation(
    tenantId: string,
    key: string,
    operationId: string,
    onlyReopenable: boolean,
  ): Promise<boolean> {
    const rowId = id(tenantId, key, operationId);
    const row = this.reservations.get(rowId);
    if (!row) return false;
    const reopenable =
      (row.status === 'Released' || row.status === 'Expired') && row.committedAmount === null;
    if (onlyReopenable && !reopenable) return false;
    return this.reservations.delete(rowId);
  }

  async ensureCounter(tenantId: string, key: string, periodKey: string, nowUtc: Date): Promise<void> {
    const rowId = id(tenantId, key, periodKey);
    if (this.counters.has(rowId)) return;
    this.counters.set(rowId, {
      tenantId,
      key,
      periodKey,
      used: 0,
      reserved: 0,
      sequence: 0,
      updatedAtUtc: nowUtc,
    });
  }

  async addReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    amount: number,
    limit: number | null,
    nowUtc: Date,
  ): Promise<boolean> {
    const counter = this.counters.get(id(tenantId, key, periodKey));
    if (!counter) return false;
    if (limit !== null && counter.used + counter.reserved + amount > limit) return false;
    this.touch(counter, { reserved: counter.reserved + amount }, nowUtc);
    return true;
  }

  async closeReservation(
    tenantId: string,
    key: string,
    operationId: string,
    from: QuotaReservationStatus,
    to: QuotaReservationStatus,
    committedAmount: number | null | undefined,
    nowUtc: Date,
  ): Promise<boolean> {
    const row = this.reservations.get(id(tenantId, key, operationId));
    if (!row || row.status !== from) return false;
    row.status = to;
    row.closedAtUtc = nowUtc;
    if (committedAmount !== undefined) row.committedAmount = committedAmount;
    return true;
  }

  async settleReserved(
    tenantId: string,
    key: string,
    periodKey: string,
    reserved: number,
    usedIncrement: number,
    nowUtc: Date,
  ): Promise<void> {
    const counter = this.counters.get(id(tenantId, key, periodKey));
    if (!counter) return;
    this.touch(
      counter,
      {
        reserved: counter.reserved >= reserved ? counter.reserved - reserved : 0,
        used: counter.used + usedIncrement,
      },
      nowUtc,
    );
  }

  async returnUsed(
    tenantId: string,
    key: string,
    periodKey: string,
    amount: number,
    nowUtc: Date,
  ): Promise<void> {
    const counter = this.counters.get(id(tenantId, key, periodKey));
    if (!counter) return;
    this.touch(counter, { used: counter.used >= amount ? counter.used - amount : 0 }, nowUtc);
  }

  async findCounter(tenantId: string, key: string, periodKey: string): Promise<QuotaCounterRow | null> {
    const counter = this.counters.get(id(tenantId, key, periodKey));
    return counter ? { ...counter } : null;
  }

  async listDueReservations(nowUtc: Date, batchSize: number): Promise<QuotaReservationRow[]> {
    return [...this.reservations.values()]
      .filter((r) => r.status === 'Reserved' && r.expiresAtUtc !== null && r.expiresAtUtc <= nowUtc)
      .sort((a, b) => (a.expiresAtUtc?.getTime() ?? 0) - (b.expiresAtUtc?.getTime() ?? 0))
      .slice(0, batchSize)
      .map((r) => ({ ...r }));
  }

  async listLiveCounters(sinceUtc: Date): Promise<QuotaCounterRow[]> {
    return [...this.counters.values()]
      .filter((c) => c.periodKey === 'ongoing' || c.updatedAtUtc >= sinceUtc)
      .map((c) => ({ ...c }));
  }

  private touch(counter: QuotaCounterRow, patch: Partial<QuotaCounterRow>, nowUtc: Date): void {
    Object.assign(counter, patch, { sequence: counter.sequence + 1, updatedAtUtc: nowUtc });
  }
}

function id(tenantId: string, key: string, third: string): string {
  return `${tenantId}|${key}|${third}`;
}
