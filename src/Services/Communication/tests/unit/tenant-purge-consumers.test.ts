import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { Prisma, type PrismaClient } from '@prisma/client';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import { bindTenantPurgeConsumers } from '../../src/application/event-handlers/tenant-purge-consumers.js';
import { TenantPurgeEventTypes } from '../../src/contracts/events/tenant-purge-events.js';
import {
  PrismaTenantDataPurger,
  TENANT_PURGE_RETAINED,
  TENANT_PURGE_STEPS,
} from '../../src/infrastructure/persistence/prisma-tenant-data-purger.js';

// V2-F5-L11: participante de purga de Communication, con dos oficinas en una base en memoria.
type Row = Record<string, unknown>;
type Where = Record<string, unknown>;

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const NOW = new Date('2026-12-04T15:03:35.123Z');

const delegateOf = (model: string): string => model.charAt(0).toLowerCase() + model.slice(1);
const knownDelegates = new Set(Prisma.dmmf.datamodel.models.map((m) => delegateOf(m.name)));

function matches(row: Row, where: Where): boolean {
  return Object.entries(where).every(([key, value]) => {
    if (key === 'NOT') return !matches(row, value as Where);
    if (key === 'OR') return (value as Where[]).some((w) => matches(row, w));
    if (key === 'AND') return (value as Where[]).every((w) => matches(row, w));
    return (row[key] ?? null) === value;
  });
}

/** Base en memoria con la forma mínima de Prisma: deleteMany/create por delegado y $transaction atómica. */
class FakeDatabase {
  private tables = new Map<string, Row[]>();

  rows(model: string): Row[] {
    const name = delegateOf(model);
    const rows = this.tables.get(name) ?? [];
    this.tables.set(name, rows);
    return rows;
  }

  seed(model: string, row: Row): void {
    this.rows(model).push(row);
  }

  count(model: string, tenantId: string): number {
    return this.rows(model).filter((r) => r['TenantId'] === tenantId).length;
  }

  client(): PrismaClient {
    const tx = new Proxy(
      {},
      {
        get: (_target, name: string) => {
          if (!knownDelegates.has(name)) throw new Error(`Unknown Prisma delegate ${name}`);
          return {
            deleteMany: async ({ where }: { where: Where }) => {
              const rows = this.tables.get(name) ?? [];
              const kept = rows.filter((r) => !matches(r, where));
              this.tables.set(name, kept);
              return { count: rows.length - kept.length };
            },
            create: async ({ data }: { data: Row }) => {
              const rows = this.tables.get(name) ?? [];
              rows.push({ ...data });
              this.tables.set(name, rows);
              return data;
            },
          };
        },
      },
    );
    const client = {
      $transaction: async <T>(work: (t: unknown) => Promise<T>): Promise<T> => {
        const before = new Map([...this.tables].map(([k, v]) => [k, v.map((r) => ({ ...r }))]));
        try {
          return await work(tx);
        } catch (err) {
          this.tables = before;
          throw err;
        }
      },
    };
    return client as unknown as PrismaClient;
  }
}

function seedOffice(db: FakeDatabase, tenantId: string): number {
  for (const step of TENANT_PURGE_STEPS) db.seed(step.model, { TenantId: tenantId, Id: randomUUID() });
  for (const retained of TENANT_PURGE_RETAINED)
    db.seed(retained.model, { TenantId: tenantId, Id: randomUUID() });
  return TENANT_PURGE_STEPS.length;
}

function purgeRequest(tenantId: string, purgeRunId: string, attempt: number): IncomingEnvelope {
  const eventId = randomUUID();
  return {
    eventId,
    eventType: TenantPurgeEventTypes.Requested,
    tenantId,
    correlationId: 'corr-purge',
    occurredOnUtc: NOW.toISOString(),
    payload: {
      eventId,
      tenantId,
      correlationId: 'corr-purge',
      occurredOn: NOW.toISOString(),
      purgedTenantId: tenantId,
      purgeRunId,
      attempt,
      closedAtUtc: '2026-08-01T00:00:00Z',
      requestedAtUtc: NOW.toISOString(),
    },
  };
}

function bind(db: FakeDatabase): (env: IncomingEnvelope) => Promise<void> {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  bindTenantPurgeConsumers((type, handler) => handlers.set(type, handler), {
    purger: new PrismaTenantDataPurger(db.client()),
    platform: { getPlatformTenantId: () => PLATFORM },
    clock: () => NOW,
  });
  const handler = handlers.get(TenantPurgeEventTypes.Requested);
  if (!handler) throw new Error('No handler for tenant.purge_requested.v1');
  return handler;
}

function acks(db: FakeDatabase, tenantId: string): Row[] {
  return db
    .rows('OutboxMessage')
    .filter((r) => r['TenantId'] === tenantId && r['EventType'] === TenantPurgeEventTypes.StepCompleted)
    .map((r) => JSON.parse(String(r['Payload'])) as Row);
}

describe('CommunicationTenantPurgeConsumerTests', () => {
  it('Deletes_only_the_target_tenant', async () => {
    const db = new FakeDatabase();
    const target = randomUUID();
    const other = randomUUID();
    const seeded = seedOffice(db, target);
    seedOffice(db, other);
    const run = randomUUID();

    await bind(db)(purgeRequest(target, run, 1));

    for (const step of TENANT_PURGE_STEPS) {
      const left = step.model === 'OutboxMessage' ? acks(db, target).length : db.count(step.model, target);
      expect({ model: step.model, left }).toEqual({
        model: step.model,
        left: step.model === 'OutboxMessage' ? 1 : 0,
      });
      expect({ model: step.model, other: db.count(step.model, other) }).toEqual({
        model: step.model,
        other: 1,
      });
    }
    for (const retained of TENANT_PURGE_RETAINED) expect(db.count(retained.model, target)).toBe(1);

    const [ack] = acks(db, target);
    expect(ack).toMatchObject({
      eventType: 'tenant.purge_step_completed.v1',
      tenantId: target,
      correlationId: 'corr-purge',
      purgedTenantId: target,
      purgeRunId: run,
      service: 'Communication',
      completedAtUtc: NOW.toISOString(),
      deletedRecords: seeded,
      deletedFiles: 0,
      retainedLegalExceptions: ['office_audit_records'],
    });
    expect(acks(db, other)).toEqual([]);
  });

  it('Second_request_is_harmless', async () => {
    const db = new FakeDatabase();
    const target = randomUUID();
    const other = randomUUID();
    seedOffice(db, target);
    seedOffice(db, other);
    const run = randomUUID();
    const handle = bind(db);

    await handle(purgeRequest(target, run, 1));
    await handle(purgeRequest(target, run, 2));

    const sent = acks(db, target);
    expect(sent).toHaveLength(2);
    expect(sent[1]).toMatchObject({ purgeRunId: run, service: 'Communication', deletedRecords: 0 });
    for (const step of TENANT_PURGE_STEPS) expect(db.count(step.model, other)).toBe(1);
  });

  it('ignores a request for the platform tenant', async () => {
    const db = new FakeDatabase();
    seedOffice(db, PLATFORM);

    await bind(db)(purgeRequest(PLATFORM.toUpperCase(), randomUUID(), 1));

    for (const step of TENANT_PURGE_STEPS) expect(db.count(step.model, PLATFORM)).toBe(1);
    expect(acks(db, PLATFORM)).toEqual([]);
    expect(acks(db, PLATFORM.toUpperCase())).toEqual([]);
  });

  it('ignores a request without purge run', async () => {
    const db = new FakeDatabase();
    const target = randomUUID();
    seedOffice(db, target);
    const env = purgeRequest(target, randomUUID(), 1);

    await bind(db)({ ...env, payload: { ...env.payload, purgeRunId: undefined } });

    expect(db.count('Message', target)).toBe(1);
    expect(acks(db, target)).toEqual([]);
  });

  it('sends the acknowledgement with the fields of the .NET contract', async () => {
    const db = new FakeDatabase();
    const target = randomUUID();
    seedOffice(db, target);

    await bind(db)(purgeRequest(target, randomUUID(), 1));

    // Mismo fixture que deserializa TenantPurgeStepCompletedContractTests (BuildingBlocks.Tests).
    const fixture = JSON.parse(
      readFileSync(join(__dirname, '..', 'fixtures', 'tenant.purge_step_completed.v1.json'), 'utf8'),
    ) as Row;
    const [ack] = acks(db, target);
    expect(Object.keys(ack ?? {}).sort()).toEqual(Object.keys(fixture).sort());
    for (const [key, value] of Object.entries(fixture)) expect(typeof ack?.[key]).toBe(typeof value);
  });
});
