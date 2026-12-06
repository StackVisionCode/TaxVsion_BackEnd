import { describe, expect, it, vi } from 'vitest';
import { bindSubscriptionConsumers } from '../../src/application/event-handlers/subscription-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import { PlanGuard } from '../../src/application/use-cases/settings-use-cases.js';
import type { TenantCommunicationLimitsSnapshot } from '../../src/domain/settings/tenant-communication-limits.js';

/**
 * V2-F5-L14 (GAP-13): Cancelled y Expired cortan Communication igual que Suspended. Subscription manda
 * `GrantsAccess = false` y los módulos apagados; la proyección queda suspendida y sin módulos.
 */
describe('CommunicationAccessState', () => {
  async function projectionFor(status: string): Promise<TenantCommunicationLimitsSnapshot> {
    const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    const upsert = vi.fn();
    const modulesCache = { invalidate: vi.fn() };
    bindSubscriptionConsumers((eventType, handler) => void handlers.set(eventType, handler), {
      limits: { findByTenantId: vi.fn(), upsert } as never,
      modulesCache,
    });

    await handlers.get('subscription.entitlements_changed.v1')?.({
      eventId: `evt-${status}`,
      eventType: 'subscription.entitlements_changed.v1',
      tenantId: 'tenant-1',
      correlationId: 'corr-access',
      occurredOnUtc: new Date().toISOString(),
      // Lo que publica Subscription sin acceso: módulos en False, límites conservados.
      payload: {
        PlanCode: 'pro',
        RevisionNumber: 7,
        SubscriptionStatus: status,
        GrantsAccess: false,
        EntitlementValues: {
          'module.communication': 'False',
          'communication.max_participants_per_meeting': '10',
          'communication.recording_enabled': 'True',
          'communication.calls_enabled': 'True',
        },
      },
    });

    expect(modulesCache.invalidate).toHaveBeenCalledWith('tenant-1');
    return upsert.mock.calls[0]?.[0] as TenantCommunicationLimitsSnapshot;
  }

  async function guardFor(snapshot: TenantCommunicationLimitsSnapshot) {
    const guard = new PlanGuard(
      { findByTenantId: vi.fn().mockResolvedValue(null) } as never,
      { findByTenantId: vi.fn().mockResolvedValue(snapshot) } as never,
      {
        resolve: vi.fn().mockResolvedValue({
          meeting: { maxParticipants: 10 },
          ceilings: { callsAllowed: true, recordingAllowed: true, supportAllowed: true },
        }),
      } as never,
    );
    return {
      calls: await guard.canUseFeature({ tenantId: 'tenant-1', feature: 'calls' }),
      meetings: await guard.canUseFeature({ tenantId: 'tenant-1', feature: 'meetings' }),
      recording: await guard.canUseFeature({ tenantId: 'tenant-1', feature: 'recording' }),
      meetingRejected: !(await guard.canCreateMeeting({ tenantId: 'tenant-1', requestedMaxParticipants: 2 }))
        .isSuccess,
    };
  }

  async function expectBlockedLikeSuspended(status: string): Promise<void> {
    const projection = await projectionFor(status);
    const suspended = await projectionFor('Suspended');

    expect(projection.isSuspended).toBe(true);
    expect(projection.enabledModules).toEqual([]);
    // Los límites del plan se conservan: nada se borra.
    expect(projection.maxMeetingParticipants).toBe(10);
    const access = await guardFor(projection);
    expect(access).toEqual({ calls: false, meetings: false, recording: false, meetingRejected: true });
    expect(access).toEqual(await guardFor(suspended));
  }

  it('Cancelled_subscription_blocks_access', async () => {
    await expectBlockedLikeSuspended('Cancelled');
  });

  it('Expired_subscription_blocks_access', async () => {
    await expectBlockedLikeSuspended('Expired');
  });
});
