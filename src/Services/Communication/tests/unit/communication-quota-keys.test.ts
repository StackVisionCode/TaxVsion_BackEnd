import { describe, expect, it, vi } from 'vitest';
import { bindSubscriptionConsumers } from '../../src/application/event-handlers/subscription-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { TenantCommunicationLimitsSnapshot } from '../../src/domain/settings/tenant-communication-limits.js';

// COM-009: tres claves nuevas; `unlimited` (valor de plataforma) y ausente = sin tope, un número = tope.
async function projected(
  entitlementValues: Record<string, string>,
): Promise<TenantCommunicationLimitsSnapshot> {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  const upsert = vi.fn();
  bindSubscriptionConsumers((eventType, handler) => void handlers.set(eventType, handler), {
    limits: { findByTenantId: vi.fn(), upsert } as never,
  } as never);

  await handlers.get('subscription.entitlements_changed.v1')?.({
    eventId: 'evt-quota',
    eventType: 'subscription.entitlements_changed.v1',
    tenantId: 'tenant-1',
    occurredOnUtc: new Date().toISOString(),
    payload: { PlanCode: 'enterprise', RevisionNumber: 4, EntitlementValues: entitlementValues },
  });
  return upsert.mock.calls[0]?.[0] as TenantCommunicationLimitsSnapshot;
}

describe('Communication quota keys in the limits projection', () => {
  it('a number is the limit of each new key', async () => {
    const snapshot = await projected({
      'communication.recording_minutes_per_period': '600',
      'communication.transcript_minutes_per_period': '300',
      'communication.max_concurrent_meetings': '3',
    });

    expect(snapshot).toMatchObject({
      recordingMinutesPerPeriod: 600,
      transcriptMinutesPerPeriod: 300,
      maxConcurrentMeetings: 3,
    });
  });

  it('unlimited and a missing key are both without limit', async () => {
    const snapshot = await projected({ 'communication.recording_minutes_per_period': 'unlimited' });

    expect(snapshot.recordingMinutesPerPeriod).toBeNull();
    expect(snapshot.transcriptMinutesPerPeriod).toBeNull();
    expect(snapshot.maxConcurrentMeetings).toBeNull();
  });
});
