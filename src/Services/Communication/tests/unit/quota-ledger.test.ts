import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { QuotaLedger } from '../../src/application/services/quota-ledger.js';
import { QuotaReservationRequest } from '../../src/domain/usage/quota-reservation-request.js';
import { QuotaErrorCodes } from '../../src/domain/usage/quota-errors.js';
import { InMemoryQuotaLedgerStore } from '../helpers/in-memory-quota-ledger-store.js';

// Mismo contrato que BuildingBlocks.Quotas (QuotaLedgerTests de .NET).
const key = 'communication.recording_minutes_per_period';
const period = '2026-11-15';
const now = new Date('2026-11-20T10:00:00Z');

function setup() {
  const store = new InMemoryQuotaLedgerStore();
  return { store, ledger: new QuotaLedger(store, () => now) };
}

function request(input: {
  tenantId: string;
  operationId?: string;
  amount?: number;
  limit?: number | null;
  mode?: 'Measure' | 'Enforce';
  periodKey?: string;
  expiresAtUtc?: Date | null;
}): QuotaReservationRequest {
  const created = QuotaReservationRequest.create({
    tenantId: input.tenantId,
    key,
    periodKey: input.periodKey ?? period,
    amount: input.amount ?? 10,
    operationId: input.operationId ?? randomUUID(),
    limit: input.limit === undefined ? 100 : input.limit,
    mode: input.mode ?? 'Enforce',
    expiresAtUtc: input.expiresAtUtc ?? null,
  });
  if (!created.isSuccess) throw new Error(created.error.code);
  return created.value;
}

describe('QuotaReservationRequest', () => {
  it('rejects an empty tenant, a non-positive amount, a negative limit and a long operation id', () => {
    const base = { tenantId: randomUUID(), key, periodKey: period, amount: 1, operationId: 'op', limit: 1 };
    const invalid = [
      { ...base, tenantId: '' },
      { ...base, amount: 0 },
      { ...base, amount: 1.5 },
      { ...base, limit: -1 },
      { ...base, operationId: 'x'.repeat(129) },
      { ...base, key: '' },
    ];
    for (const input of invalid) {
      const result = QuotaReservationRequest.create(input);
      expect(!result.isSuccess && result.error.code).toBe(QuotaErrorCodes.InvalidRequest);
    }
  });
});

describe('QuotaLedger', () => {
  it('reserves, then commits the actual amount and frees the rest', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();
    const op = randomUUID();

    const reserved = await ledger.tryReserve(request({ tenantId, operationId: op, amount: 60 }));
    expect(reserved.isSuccess && reserved.value.decision).toBe('Reserved');
    expect(reserved.isSuccess && reserved.value.usage.reserved).toBe(60);

    const committed = await ledger.commit(tenantId, key, op, 12);
    expect(committed.isSuccess && committed.value).toMatchObject({ used: 12, reserved: 0 });
  });

  it('repeating the same operation does not consume twice; another amount is a mismatch', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();
    const op = randomUUID();

    await ledger.tryReserve(request({ tenantId, operationId: op }));
    const again = await ledger.tryReserve(request({ tenantId, operationId: op }));
    expect(again.isSuccess && again.value.decision).toBe('AlreadyReserved');
    expect(again.isSuccess && again.value.usage.reserved).toBe(10);

    const other = await ledger.tryReserve(request({ tenantId, operationId: op, amount: 11 }));
    expect(!other.isSuccess && other.error.code).toBe(QuotaErrorCodes.OperationMismatch);

    await ledger.commit(tenantId, key, op);
    const afterCommit = await ledger.commit(tenantId, key, op);
    expect(afterCommit.isSuccess && afterCommit.value.used).toBe(10);
  });

  it('in Enforce, what does not fit leaves nothing behind; in Measure it is reserved and flagged', async () => {
    const { ledger, store } = setup();
    const tenantId = randomUUID();

    await ledger.tryReserve(request({ tenantId, amount: 95 }));
    const denied = await ledger.tryReserve(request({ tenantId, operationId: 'denied', amount: 10 }));
    expect(denied.isSuccess && denied.value).toMatchObject({
      decision: 'Exceeded',
      limitExceeded: true,
      isAllowed: false,
    });
    expect(await store.findReservation(tenantId, key, 'denied')).toBeNull();
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(95);

    const measured = await ledger.tryReserve(
      request({ tenantId, operationId: 'measured', amount: 10, mode: 'Measure' }),
    );
    expect(measured.isSuccess && measured.value).toMatchObject({
      decision: 'Reserved',
      limitExceeded: true,
      isAllowed: true,
    });
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(105);
  });

  it('a null limit is unlimited and still counts', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();

    const result = await ledger.tryReserve(request({ tenantId, amount: 5_000, limit: null }));

    expect(result.isSuccess && result.value).toMatchObject({ decision: 'Reserved', limitExceeded: false });
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(5_000);
  });

  it('a released operation can reserve again; a committed one can give its unit back', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();
    const op = randomUUID();

    await ledger.tryReserve(request({ tenantId, operationId: op }));
    const released = await ledger.release(tenantId, key, op);
    expect(released.isSuccess && released.value).toMatchObject({ used: 0, reserved: 0 });
    expect((await ledger.release(tenantId, key, op)).isSuccess).toBe(true);

    const again = await ledger.tryReserve(request({ tenantId, operationId: op }));
    expect(again.isSuccess && again.value.decision).toBe('Reserved');

    await ledger.commit(tenantId, key, op, 4);
    const back = await ledger.releaseUnit(tenantId, key, op);
    expect(back.isSuccess && back.value.used).toBe(0);
  });

  it('rejects committing more than reserved and acting on a missing or closed reservation', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();
    const op = randomUUID();

    expect(await codeOf(ledger.commit(tenantId, key, 'missing'))).toBe(QuotaErrorCodes.ReservationNotFound);
    await ledger.tryReserve(request({ tenantId, operationId: op }));
    expect(await codeOf(ledger.commit(tenantId, key, op, 11))).toBe(QuotaErrorCodes.CommitExceedsReservation);
    expect(await codeOf(ledger.releaseUnit(tenantId, key, op))).toBe(QuotaErrorCodes.ReservationNotOpen);
    await ledger.commit(tenantId, key, op);
    expect(await codeOf(ledger.release(tenantId, key, op))).toBe(QuotaErrorCodes.ReservationNotOpen);
  });

  it('expires only due reservations, frees them and reports what changed', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();

    await ledger.tryReserve(
      request({ tenantId, operationId: 'due', expiresAtUtc: new Date('2026-11-20T09:00:00Z') }),
    );
    await ledger.tryReserve(
      request({ tenantId, operationId: 'later', expiresAtUtc: new Date('2026-11-21T09:00:00Z') }),
    );

    const changed = await ledger.expire(now);

    expect(changed).toHaveLength(1);
    expect(changed[0]).toMatchObject({ tenantId, key, periodKey: period, reserved: 10 });
    expect(await codeOf(ledger.commit(tenantId, key, 'due'))).toBe(QuotaErrorCodes.ReservationNotOpen);
  });

  it('the sequence goes up with every change of the counter', async () => {
    const { ledger } = setup();
    const tenantId = randomUUID();
    const op = randomUUID();

    const first = await ledger.tryReserve(request({ tenantId, operationId: op }));
    const committed = await ledger.commit(tenantId, key, op, 3);

    const s1 = first.isSuccess ? first.value.usage.sequence : 0;
    const s2 = committed.isSuccess ? committed.value.sequence : 0;
    expect(s2).toBeGreaterThan(s1);
  });
});

async function codeOf(
  promise: Promise<{ isSuccess: boolean; error?: { code: string } }>,
): Promise<string | null> {
  const result = await promise;
  return result.isSuccess ? null : (result.error?.code ?? null);
}
