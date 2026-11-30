import { describe, expect, it, vi } from 'vitest';
import { bindSubscriptionConsumers } from '../../src/application/event-handlers/subscription-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';

/**
 * PB-11: la suspensión la decide `GrantsAccess` (la regla de acceso de Subscription), no el literal
 * "Suspended". Un mensaje viejo sin el campo sigue con la regla de siempre.
 */
describe('subscription.entitlements_changed — GrantsAccess', () => {
  async function isSuspendedFor(payload: Record<string, unknown>): Promise<boolean> {
    const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    const upsert = vi.fn();
    bindSubscriptionConsumers((eventType, handler) => void handlers.set(eventType, handler), {
      limits: { findByTenantId: vi.fn(), upsert } as never,
    } as never);

    await handlers.get('subscription.entitlements_changed.v1')?.({
      eventId: 'evt-ga',
      eventType: 'subscription.entitlements_changed.v1',
      tenantId: 'tenant-1',
      correlationId: 'corr-ga',
      occurredOnUtc: new Date().toISOString(),
      payload: { PlanCode: 'pro', RevisionNumber: 3, EntitlementValues: {}, ...payload },
    });

    return (upsert.mock.calls[0]?.[0] as { isSuspended: boolean }).isSuspended;
  }

  it('suspende cuando la suscripción no da acceso, aunque el estado no sea Suspended', async () => {
    expect(await isSuspendedFor({ SubscriptionStatus: 'Cancelled', GrantsAccess: false })).toBe(true);
    expect(await isSuspendedFor({ SubscriptionStatus: 'Active', GrantsAccess: false })).toBe(true);
  });

  it('no suspende cuando la suscripción da acceso', async () => {
    expect(await isSuspendedFor({ SubscriptionStatus: 'PastDue', GrantsAccess: true })).toBe(false);
  });

  it('un mensaje viejo sin GrantsAccess sigue comparando con Suspended', async () => {
    expect(await isSuspendedFor({ SubscriptionStatus: 'Suspended' })).toBe(true);
    expect(await isSuspendedFor({ SubscriptionStatus: 'Cancelled' })).toBe(false);
    expect(await isSuspendedFor({ SubscriptionStatus: 'Suspended', GrantsAccess: null })).toBe(true);
  });
});
