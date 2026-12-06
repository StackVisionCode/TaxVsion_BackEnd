import { randomUUID } from 'node:crypto';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  PlatformOperatorAudit,
  maskOperatorIp,
  platformReason,
  serializeAuditSnapshot,
} from '../../src/application/services/platform-operator-audit.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import { logger } from '../../src/infrastructure/logger/logger.js';

const PLATFORM_TENANT = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';

function auditWith(enabled = true, enqueue?: (event: IntegrationEvent) => Promise<void>) {
  const events: IntegrationEvent[] = [];
  const service = new PlatformOperatorAudit({
    publisher: { enqueue: enqueue ?? (async (event) => void events.push(event)) },
    platform: { getPlatformTenantId: () => PLATFORM_TENANT },
    enabled,
  });
  return { service, events };
}

const operator = { userId: randomUUID(), ip: '203.0.113.77', correlationId: 'req-1' };

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllEnvs();
});

describe('PlatformOperatorAudit', () => {
  it('enqueues the .NET contract with the platform tenant and the office as target', async () => {
    const { service, events } = auditWith();
    const office = randomUUID();

    await service.record(operator, {
      action: 'communication.tenant_constraints_updated',
      resourceType: 'CommunicationTenantConstraints',
      resourceId: office,
      targetTenantId: office,
      reason: '  Office asked for a lower ceiling  ',
      before: { maxMeetingParticipants: '10' },
      after: { maxMeetingParticipants: '5' },
    });

    expect(events).toHaveLength(1);
    const wire = JSON.parse(JSON.stringify(events[0])) as Record<string, unknown>;
    expect(wire).toMatchObject({
      eventType: 'platform.operator_action.recorded.v1',
      tenantId: PLATFORM_TENANT,
      correlationId: 'req-1',
      operatorUserId: operator.userId,
      action: 'communication.tenant_constraints_updated',
      resourceType: 'CommunicationTenantConstraints',
      resourceId: office,
      targetTenantId: office,
      outcome: 'Succeeded',
      reason: 'Office asked for a lower ceiling',
      ticketId: null,
      beforeJson: '{"maxMeetingParticipants":"10"}',
      afterJson: '{"maxMeetingParticipants":"5"}',
      isSensitiveRead: false,
      ipMasked: '203.0.113.0/24',
      sourceService: 'Communication',
    });
    expect(wire['eventId']).toEqual(expect.any(String));
    // .NET lee OccurredOn; el sobre de Node trae occurredOnUtc.
    expect(wire['occurredOn']).toBe(wire['occurredOnUtc']);
  });

  it('a short reason does not travel and the record is still enqueued', async () => {
    const { service, events } = auditWith();

    await service.record(operator, {
      action: 'communication.quota_policy_changed',
      resourceType: 'CommunicationQuotaPolicy',
      resourceId: 'global',
      reason: 'too short',
    });

    expect(events).toHaveLength(1);
    expect(events[0]).toMatchObject({ reason: null });
  });

  it.each([
    [{ newPassword: 'x' }],
    [{ access_token: 'x' }],
    [{ nested: { clientSecret: 'x' } }],
    [{ items: [{ EIN: '12-3456789' }] }],
    [{ bank: { 'routing-number': '1' } }],
    [{ note: 'x'.repeat(2001) }],
  ])(
    'a snapshot with sensitive data is not enqueued and the action does not fail (case %#)',
    async (after) => {
      const warn = vi.spyOn(logger, 'warn').mockImplementation(() => undefined);
      const { service, events } = auditWith();

      await expect(
        service.record(operator, {
          action: 'communication.platform_settings_updated',
          resourceType: 'CommunicationPlatformSettings',
          resourceId: 'platform',
          after,
        }),
      ).resolves.toBeUndefined();

      expect(events).toEqual([]);
      expect(warn).toHaveBeenCalled();
    },
  );

  it('a disabled audit enqueues nothing', async () => {
    const { service, events } = auditWith(false);

    await service.record(operator, {
      action: 'communication.recording_recomposed',
      resourceType: 'RecordingSession',
      resourceId: randomUUID(),
    });

    expect(events).toEqual([]);
  });

  it('a failing outbox does not break the action that already succeeded', async () => {
    const error = vi.spyOn(logger, 'error').mockImplementation(() => undefined);
    const { service } = auditWith(true, async () => {
      throw new Error('db down');
    });

    await expect(
      service.record(operator, {
        action: 'communication.recording_diagnosed',
        resourceType: 'Meeting',
        resourceId: 'm',
      }),
    ).resolves.toBeUndefined();
    expect(error).toHaveBeenCalled();
  });
});

describe('serializeAuditSnapshot', () => {
  it('keeps keys that only look like a short code', () => {
    const result = serializeAuditSnapshot({ reinstated: true, tokens: undefined });
    expect(result.isSuccess && result.value).toBe('{"reinstated":true}');
  });

  it('null stays null', () => {
    const result = serializeAuditSnapshot(null);
    expect(result.isSuccess && result.value).toBeNull();
  });
});

describe('maskOperatorIp', () => {
  it.each([
    ['203.0.113.77', '203.0.113.0/24'],
    ['::ffff:198.51.100.9', '198.51.100.0/24'],
    ['2001:db8:abcd:12:3456:789a:bcde:f012', '2001:db8:abcd::/48'],
    ['2001:db8::1', '2001:db8::/48'],
    ['fe80::1%eth0', 'fe80::/48'],
    ['not-an-ip', null],
    ['', null],
    [undefined, null],
  ])('%s → %s', (ip, expected) => {
    expect(maskOperatorIp(ip)).toBe(expected);
  });
});

describe('platformReason', () => {
  it.each([
    ['123456789', null],
    ['  1234567890  ', '1234567890'],
    ['x'.repeat(500), 'x'.repeat(500)],
    ['x'.repeat(501), null],
    [null, null],
  ])('reason case %#', (raw, expected) => {
    expect(platformReason(raw)).toBe(expected);
  });
});

describe('config.platformAudit', () => {
  it('is on by default', async () => {
    const { config } = await import('../../src/infrastructure/config.js');
    expect(config.platformAudit.enabled).toBe(true);
  });

  it('PLATFORM_AUDIT_ENABLED=false turns it off', async () => {
    vi.stubEnv('PLATFORM_AUDIT_ENABLED', 'false');
    vi.resetModules();
    const { config } = await import('../../src/infrastructure/config.js');
    expect(config.platformAudit.enabled).toBe(false);
  });
});
