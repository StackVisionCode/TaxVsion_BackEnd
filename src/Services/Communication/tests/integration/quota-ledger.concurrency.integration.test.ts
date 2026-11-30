import { randomUUID } from 'node:crypto';
import { afterAll, describe, expect, it } from 'vitest';
import { PrismaClient } from '@prisma/client';
import { PrismaQuotaLedgerStore } from '../../src/infrastructure/persistence/prisma-quota-ledger-store.js';
import { QuotaLedger } from '../../src/application/services/quota-ledger.js';
import { QuotaReservationRequest } from '../../src/domain/usage/quota-reservation-request.js';

/**
 * COM-009 / PB-07 con SQL Server real: el UPDATE condicional del libro nunca deja pasar dos reservas por el último
 * hueco, ni cuando la fila del período todavía no existe. Oficina aleatoria; se borra al final.
 */
const prisma = new PrismaClient();
const ledger = new QuotaLedger(new PrismaQuotaLedgerStore(prisma));
const tenantId = randomUUID();

function request(
  key: string,
  periodKey: string,
  limit: number | null,
  operationId = randomUUID(),
  expiresAtUtc: Date | null = null,
) {
  const created = QuotaReservationRequest.create({
    tenantId,
    key,
    periodKey,
    amount: 1,
    operationId,
    limit,
    mode: 'Enforce',
    expiresAtUtc,
  });
  if (!created.isSuccess) throw new Error(created.error.code);
  return created.value;
}

afterAll(async () => {
  await prisma.quotaReservation.deleteMany({ where: { TenantId: tenantId } });
  await prisma.quotaCounter.deleteMany({ where: { TenantId: tenantId } });
  await prisma.$disconnect();
});

describe('QuotaLedger (SQL Server) — concurrency', () => {
  it('two meetings for the last slot: exactly one wins, even when the period row does not exist yet', async () => {
    const key = 'communication.max_concurrent_meetings';
    const results = await Promise.all([
      ledger.tryReserve(request(key, 'ongoing', 1)),
      ledger.tryReserve(request(key, 'ongoing', 1)),
    ]);

    const allowed = results.filter((r) => r.isSuccess && r.value.isAllowed);
    expect(allowed).toHaveLength(1);
    expect((await ledger.getUsage(tenantId, key, 'ongoing')).reserved).toBe(1);
  });

  it('ten simultaneous calls against a limit of three leave exactly three open', async () => {
    const key = 'communication.max_concurrent_calls';
    const results = await Promise.all(
      Array.from({ length: 10 }, () => ledger.tryReserve(request(key, 'ongoing', 3))),
    );

    expect(results.filter((r) => r.isSuccess && r.value.isAllowed)).toHaveLength(3);
    expect((await ledger.getUsage(tenantId, key, 'ongoing')).reserved).toBe(3);
    expect(await prisma.quotaReservation.count({ where: { TenantId: tenantId, Key: key } })).toBe(3);
  });

  it('the same operation sent twice at once is reserved once', async () => {
    const key = 'communication.recording_minutes_per_period';
    const operationId = randomUUID();
    const results = await Promise.all([
      ledger.tryReserve(request(key, '2026-11-15', null, operationId)),
      ledger.tryReserve(request(key, '2026-11-15', null, operationId)),
    ]);

    expect(results.every((r) => r.isSuccess)).toBe(true);
    expect((await ledger.getUsage(tenantId, key, '2026-11-15')).reserved).toBe(1);
  });

  it('a meeting that never closes frees its slot when the reservation expires', async () => {
    const key = 'communication.max_concurrent_meetings.expiry';
    const reserved = await ledger.tryReserve(
      request(key, 'ongoing', 1, randomUUID(), new Date(Date.now() - 1_000)),
    );
    expect(reserved.isSuccess && reserved.value.isAllowed).toBe(true);

    const changed = await ledger.expire(new Date());

    expect(changed.some((usage) => usage.key === key && usage.reserved === 0)).toBe(true);
    const next = await ledger.tryReserve(request(key, 'ongoing', 1));
    expect(next.isSuccess && next.value.isAllowed).toBe(true);
  });

  it('commit keeps the actual amount and release gives the rest back', async () => {
    const key = 'communication.transcript_minutes_per_period';
    const operationId = randomUUID();
    const created = QuotaReservationRequest.create({
      tenantId,
      key,
      periodKey: '2026-11-15',
      amount: 30,
      operationId,
      limit: 100,
    });
    if (!created.isSuccess) throw new Error(created.error.code);
    await ledger.tryReserve(created.value);

    const committed = await ledger.commit(tenantId, key, operationId, 12);

    expect(committed.isSuccess && committed.value).toMatchObject({ used: 12, reserved: 0 });
    const status = await prisma.quotaReservation.findUnique({
      where: { TenantId_Key_OperationId: { TenantId: tenantId, Key: key, OperationId: operationId } },
    });
    expect(status).toMatchObject({ Status: 'Committed', CommittedAmount: 12 });
  });
});
