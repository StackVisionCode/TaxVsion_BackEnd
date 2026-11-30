import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { QuotaLedger } from '../../src/application/services/quota-ledger.js';
import { UsageSummaryPublisher } from '../../src/application/services/usage-summary-publisher.js';
import { UsagePeriod } from '../../src/domain/usage/usage-period.js';
import type { QuotaUsage } from '../../src/domain/usage/quota-usage.js';
import type { TenantUsageSummaryChangedEvent } from '../../src/contracts/events/usage-summary-events.js';
import { InMemoryQuotaLedgerStore } from '../helpers/in-memory-quota-ledger-store.js';
import { RecordingPublisher } from '../helpers/fake-meeting-runtime.js';

const key = 'communication.recording_minutes_per_period';
const period = UsagePeriod.monthOf(new Date('2026-11-20T10:00:00Z'), null, null);

function usage(tenantId: string, used: number, sequence: number): QuotaUsage {
  return {
    tenantId,
    key,
    periodKey: period.key,
    used,
    reserved: 0,
    sequence,
    updatedAtUtc: new Date('2026-11-20T10:00:00Z'),
  };
}

function setup() {
  let now = new Date('2026-11-20T10:00:00Z');
  const publisher = new RecordingPublisher();
  const store = new InMemoryQuotaLedgerStore();
  const ledger = new QuotaLedger(store, () => now);
  const summaries = new UsageSummaryPublisher({ publisher, ledger, clock: () => now });
  return {
    publisher,
    summaries,
    ledger,
    store,
    advance: (ms: number) => (now = new Date(now.getTime() + ms)),
  };
}

describe('UsageSummaryPublisher', () => {
  it('publishes the summary with the .NET contract and at most one every 5 minutes per office and key', async () => {
    const { publisher, summaries } = setup();
    const tenantId = randomUUID();

    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 1, 1),
      consumedBefore: 0,
      limit: 100,
    });
    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 2, 2),
      consumedBefore: 1,
      limit: 100,
    });

    expect(publisher.events).toHaveLength(1);
    const event = publisher.events[0] as TenantUsageSummaryChangedEvent;
    expect(event).toMatchObject({
      eventType: 'subscription.usage_summary_changed.v1',
      tenantId,
      key,
      periodKey: period.key,
      periodStartUtc: period.startUtc.toISOString(),
      periodEndUtc: period.endUtc?.toISOString(),
      used: 1,
      reserved: 0,
      sequence: 1,
    });
  });

  it('crossing 80 % or 100 % publishes right away', async () => {
    const { publisher, summaries } = setup();
    const tenantId = randomUUID();

    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 10, 1),
      consumedBefore: 0,
      limit: 100,
    });
    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 85, 2),
      consumedBefore: 10,
      limit: 100,
    });
    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 90, 3),
      consumedBefore: 85,
      limit: 100,
    });
    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 100, 4),
      consumedBefore: 90,
      limit: 100,
    });

    expect(publisher.events.map((e) => (e as TenantUsageSummaryChangedEvent).sequence)).toEqual([1, 2, 4]);
  });

  it('what was held back goes out once the window passes', async () => {
    const { publisher, summaries, ledger, advance } = setup();
    const tenantId = randomUUID();

    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 1, 1),
      consumedBefore: 0,
      limit: null,
    });
    await summaries.changed({
      tenantId,
      period,
      usage: usage(tenantId, 2, 2),
      consumedBefore: 1,
      limit: null,
    });
    await summaries.flushPending();
    expect(publisher.events).toHaveLength(1);

    advance(5 * 60_000);
    await summaries.flushPending();

    expect(publisher.events).toHaveLength(2);
    expect(ledger).toBeDefined();
  });
});
