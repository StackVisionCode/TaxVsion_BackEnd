import { randomUUID } from 'node:crypto';
import {
  QuotaModeEventTypes,
  type QuotaEnforcementModeChangedEvent,
} from '../../contracts/events/quota-mode-events.js';
import { CommunicationQuotaKeys } from '../../domain/usage/communication-quota.js';
import {
  CommunicationQuotaPolicy,
  type CommunicationQuotaPolicySnapshot,
} from '../../domain/usage/communication-quota-policy.js';
import type { CommunicationQuotaPolicyRepository } from '../ports/communication-quota-policy-repository.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';

const OWNER = 'Communication';

/** Cuotas del libro: siguen el interruptor de la plataforma. */
const LEDGER_KEYS = [
  CommunicationQuotaKeys.RecordingMinutes,
  CommunicationQuotaKeys.TranscriptMinutes,
  CommunicationQuotaKeys.ConcurrentMeetings,
] as const;

/** Llamadas: se hacen cumplir siempre (con el libro o con el conteo anterior). */
const ALWAYS_ENFORCED_KEYS = [CommunicationQuotaKeys.CallMinutes, CommunicationQuotaKeys.ConcurrentCalls] as const;
const CALLS_ENFORCED_SINCE = new Date(Date.UTC(2026, 11, 1));

/**
 * Inv. 08 F3: publica por el outbox el modo de los cupos vendibles de Communication para Subscription. Al arrancar
 * anuncia el vigente (sin política guardada, el aprobado: Measure); al cambiar el interruptor, el nuevo.
 */
export class QuotaModeAnnouncer {
  constructor(
    private readonly deps: {
      readonly publisher: IntegrationEventPublisher;
      readonly policies: Pick<CommunicationQuotaPolicyRepository, 'get'>;
      readonly platformTenantId: string;
    },
  ) {}

  async announceCurrent(): Promise<void> {
    const stored = await this.deps.policies.get();
    const snapshot = (stored ?? CommunicationQuotaPolicy.createDefault(new Date(0))).toSnapshot();
    const changedAt = stored ? snapshot.updatedAtUtc : new Date(0);
    for (const key of LEDGER_KEYS) await this.publish(key, snapshot.mode, changedAt);
    for (const key of ALWAYS_ENFORCED_KEYS) await this.publish(key, 'Enforce', CALLS_ENFORCED_SINCE);
  }

  async announceChange(policy: { toSnapshot(): CommunicationQuotaPolicySnapshot }): Promise<void> {
    const snapshot = policy.toSnapshot();
    for (const key of LEDGER_KEYS) await this.publish(key, snapshot.mode, snapshot.updatedAtUtc);
  }

  private async publish(key: string, mode: QuotaEnforcementModeChangedEvent['mode'], changedAt: Date): Promise<void> {
    const event: QuotaEnforcementModeChangedEvent = {
      eventId: randomUUID(),
      eventType: QuotaModeEventTypes.Changed,
      tenantId: this.deps.platformTenantId,
      correlationId: '',
      occurredOnUtc: new Date().toISOString(),
      key,
      ownerContext: OWNER,
      mode,
      changedAtUtc: changedAt.toISOString(),
    };
    await this.deps.publisher.enqueue(event);
  }
}
