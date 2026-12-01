import { describe, expect, it } from 'vitest';
import { QuotaModeAnnouncer } from '../../src/application/services/quota-mode-announcer.js';
import { QuotaModeEventTypes, type QuotaEnforcementModeChangedEvent } from '../../src/contracts/events/quota-mode-events.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import { CommunicationQuotaPolicy } from '../../src/domain/usage/communication-quota-policy.js';

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';

function harness(stored: CommunicationQuotaPolicy | null) {
  const published: IntegrationEvent[] = [];
  const announcer = new QuotaModeAnnouncer({
    publisher: { enqueue: async (event) => void published.push(event) },
    policies: { get: async () => stored },
    platformTenantId: PLATFORM,
  });
  const byKey = () =>
    Object.fromEntries(
      (published as QuotaEnforcementModeChangedEvent[]).map((event) => [event.key, event.mode]),
    );
  return { announcer, published, byKey };
}

// Inv. 08 F3: Subscription no publica add-ons de un cupo que Communication no hace cumplir.
describe('QuotaModeAnnouncer', () => {
  it('al arrancar sin política guardada anuncia Enforce en grabación, transcripción y llamadas; Measure en reuniones', async () => {
    const { announcer, published, byKey } = harness(null);

    await announcer.announceCurrent();

    expect(byKey()).toEqual({
      'communication.recording_minutes_per_period': 'Enforce',
      'communication.transcript_minutes_per_period': 'Enforce',
      'communication.max_concurrent_meetings': 'Measure',
      'communication.max_monthly_minutes': 'Enforce',
      'communication.max_concurrent_calls': 'Enforce',
    });
    const first = published[0] as QuotaEnforcementModeChangedEvent;
    expect(first.eventType).toBe(QuotaModeEventTypes.Changed);
    expect(first.eventType).toBe('subscription.quota_enforcement_mode_changed.v1');
    expect(first.tenantId).toBe(PLATFORM);
    expect(first.ownerContext).toBe('Communication');
  });

  it('al cambiar el modo anuncia solo las cuotas del libro con la hora del cambio', async () => {
    const policy = CommunicationQuotaPolicy.createDefault();
    policy.startEnforcing('Plans are live', 'admin-1');
    const { announcer, published, byKey } = harness(policy);

    await announcer.announceChange(policy);

    expect(byKey()).toEqual({
      'communication.recording_minutes_per_period': 'Enforce',
      'communication.transcript_minutes_per_period': 'Enforce',
      'communication.max_concurrent_meetings': 'Enforce',
    });
    expect((published[0] as QuotaEnforcementModeChangedEvent).changedAtUtc).toBe(
      policy.toSnapshot().updatedAtUtc.toISOString(),
    );
  });
});
