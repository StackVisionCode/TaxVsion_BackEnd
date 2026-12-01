import { randomUUID } from 'node:crypto';
import {
  QuotaModeEventTypes,
  type QuotaEnforcementModeChangedEvent,
} from '../../contracts/events/quota-mode-events.js';
import { CommunicationQuotaKeys } from '../../domain/usage/communication-quota.js';
import {
  CommunicationQuotaPolicy,
  isKeyModeQuota,
  QUOTA_KEY_MODES_SINCE,
} from '../../domain/usage/communication-quota-policy.js';
import type { CommunicationQuotaPolicyRepository } from '../ports/communication-quota-policy-repository.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';

const OWNER = 'Communication';

/** Cuotas del libro: siguen el interruptor de la plataforma (grabación y transcripción, con su propio modo). */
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
 * anuncia el vigente (sin política guardada, el aprobado: grabación y transcripción en Enforce, reuniones en Measure);
 * al cambiar el interruptor, el nuevo.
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
    const policy = stored ?? CommunicationQuotaPolicy.createDefault(new Date(0));
    const changedAt = stored ? policy.toSnapshot().updatedAtUtc : new Date(0);
    for (const key of LEDGER_KEYS) {
      // El modo por defecto nuevo es posterior a lo que ya se anunció antes del 2026-12-01.
      const at = isKeyModeQuota(key) && changedAt < QUOTA_KEY_MODES_SINCE ? QUOTA_KEY_MODES_SINCE : changedAt;
      await this.publish(key, policy.modeFor(key), at);
    }
    for (const key of ALWAYS_ENFORCED_KEYS) await this.publish(key, 'Enforce', CALLS_ENFORCED_SINCE);
  }

  async announceChange(policy: CommunicationQuotaPolicy): Promise<void> {
    const changedAt = policy.toSnapshot().updatedAtUtc;
    for (const key of LEDGER_KEYS) await this.publish(key, policy.modeFor(key), changedAt);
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
