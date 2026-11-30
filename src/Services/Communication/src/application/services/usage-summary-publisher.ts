import { randomUUID } from 'node:crypto';
import { crossedThreshold } from '../../domain/usage/communication-quota.js';
import { consumedOf, type QuotaUsage } from '../../domain/usage/quota-usage.js';
import type { UsagePeriod } from '../../domain/usage/usage-period.js';
import {
  UsageSummaryEventTypes,
  type TenantUsageSummaryChangedEvent,
} from '../../contracts/events/usage-summary-events.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { QuotaLedger } from './quota-ledger.js';

export interface UsageChange {
  readonly tenantId: string;
  readonly period: UsagePeriod;
  readonly usage: QuotaUsage;
  /** Consumo antes del cambio, para detectar el cruce del 80 % y del 100 %. */
  readonly consumedBefore: number;
  readonly limit: number | null;
  readonly correlationId?: string | undefined;
}

interface Slot {
  periodKey: string;
  publishedAtMs: number;
  pending: { tenantId: string; key: string; period: UsagePeriod } | null;
}

/**
 * Resumen de uso para Subscription por el outbox, después de guardar el contador. Regulado: como mucho uno cada
 * 5 minutos por oficina y clave, salvo al cruzar un umbral o cambiar de período; lo retenido sale en `flushPending`
 * (barrido existente). En memoria de la instancia: con varias réplicas puede salir uno por réplica y el consumidor
 * descarta lo repetido por `sequence`.
 */
export class UsageSummaryPublisher {
  static readonly intervalMs = 5 * 60_000;

  private readonly slots = new Map<string, Slot>();

  constructor(
    private readonly deps: {
      readonly publisher: IntegrationEventPublisher;
      readonly ledger: Pick<QuotaLedger, 'getUsage'>;
      readonly clock?: (() => Date) | undefined;
    },
  ) {}

  async changed(change: UsageChange): Promise<void> {
    const crossed = crossedThreshold(change.consumedBefore, consumedOf(change.usage), change.limit) !== null;
    const slot = this.slotOf(change.tenantId, change.usage.key);
    const throttled =
      slot.periodKey === change.period.key &&
      this.nowMs() - slot.publishedAtMs < UsageSummaryPublisher.intervalMs;
    if (throttled && !crossed) {
      slot.pending = { tenantId: change.tenantId, key: change.usage.key, period: change.period };
      return;
    }
    await this.publish(change.tenantId, change.period, change.usage, change.correlationId);
  }

  /** Publica lo retenido cuya ventana ya pasó, con el contador vigente. */
  async flushPending(): Promise<number> {
    let published = 0;
    for (const slot of this.slots.values()) {
      const pending = slot.pending;
      if (!pending || this.nowMs() - slot.publishedAtMs < UsageSummaryPublisher.intervalMs) continue;
      const usage = await this.deps.ledger.getUsage(pending.tenantId, pending.key, pending.period.key);
      await this.publish(pending.tenantId, pending.period, usage);
      published += 1;
    }
    return published;
  }

  /** Publica sin regular (republicación diaria de los contadores vivos). */
  async publish(
    tenantId: string,
    period: UsagePeriod,
    usage: QuotaUsage,
    correlationId?: string,
  ): Promise<void> {
    const now = this.deps.clock?.() ?? new Date();
    const event: TenantUsageSummaryChangedEvent = {
      eventId: randomUUID(),
      eventType: UsageSummaryEventTypes.Changed,
      tenantId,
      correlationId: correlationId ?? '',
      occurredOnUtc: now.toISOString(),
      key: usage.key,
      periodKey: period.key,
      periodStartUtc: period.startUtc.toISOString(),
      periodEndUtc: period.endUtc?.toISOString() ?? null,
      used: usage.used,
      reserved: usage.reserved,
      sequence: usage.sequence,
      measuredAtUtc: (usage.updatedAtUtc ?? now).toISOString(),
    };
    await this.deps.publisher.enqueue(event);
    const slot = this.slotOf(tenantId, usage.key);
    slot.periodKey = period.key;
    slot.publishedAtMs = now.getTime();
    slot.pending = null;
  }

  private slotOf(tenantId: string, key: string): Slot {
    const id = `${tenantId}|${key}`;
    let slot = this.slots.get(id);
    if (!slot) {
      slot = { periodKey: '', publishedAtMs: Number.NEGATIVE_INFINITY, pending: null };
      this.slots.set(id, slot);
    }
    return slot;
  }

  private nowMs(): number {
    return (this.deps.clock?.() ?? new Date()).getTime();
  }
}
