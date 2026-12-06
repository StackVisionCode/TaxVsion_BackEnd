import { describe, expect, it, vi } from 'vitest';
import { bindConnectorsConsumers } from '../../src/application/event-handlers/connectors-consumers.js';
import type { NotificationRepository } from '../../src/application/ports/notification-repository.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import { defined } from '../helpers/defined.js';

/**
 * Test de contrato (regla de la Fase 0 del plan de notificaciones): los payloads de
 * abajo usan los nombres de campo EXACTOS que .NET serializa hoy (PascalCase,
 * copiados literalmente de los records en
 * BuildingBlocks/Messaging/ConnectorsIntegrationEvents/ — Fase 1B: ninguno de estos
 * 2 eventos tenia consumer en ningun servicio antes de esta fase, ni siquiera el
 * campo CreatedByUserId existia).
 */
function setup(inAppSource: 'Communication' | 'Notification' = 'Communication') {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  const register = (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => {
    handlers.set(eventType, handler);
  };
  const notifications: NotificationRepository = {
    createIfMissing: vi.fn().mockResolvedValue(true),
    findById: vi.fn(),
    markRead: vi.fn().mockResolvedValue(true),
    dismiss: vi.fn().mockResolvedValue(true),
    markAllRead: vi.fn().mockResolvedValue({ markedCount: 0, unreadCount: 0 }),
    listForUser: vi.fn(),
    countUnread: vi.fn().mockResolvedValue(0),
    markUnread: vi.fn().mockResolvedValue(true),
    markManyRead: vi.fn().mockResolvedValue({ markedCount: 0, unreadCount: 0 }),
    markManyUnread: vi.fn().mockResolvedValue({ unmarkedCount: 0, unreadCount: 0 }),
    dismissMany: vi.fn().mockResolvedValue({ dismissedCount: 0, unreadCount: 0 }),
    countForUser: vi.fn().mockResolvedValue(0),
    listSinceForUser: vi.fn().mockResolvedValue([]),
  };
  const emitter: RealtimeEmitter = {
    emitToUser: vi.fn(),
    emitToConversation: vi.fn(),
    emitToCall: vi.fn(),
    emitToMeeting: vi.fn(),
    emitToTenant: vi.fn(),
    emitToTenantStaff: vi.fn(),
    emitToTenantMembers: vi.fn(),
    emitBroadcast: vi.fn(),
  } as unknown as RealtimeEmitter;

  bindConnectorsConsumers(register, { notifications, emitter, inAppSource });
  return { handlers, notifications, emitter };
}

function envelope(eventType: string, payload: Record<string, unknown>): IncomingEnvelope {
  return {
    eventId: 'evt-1',
    eventType,
    tenantId: 'tenant-1',
    correlationId: 'corr-1',
    occurredOnUtc: new Date().toISOString(),
    payload,
  };
}

describe('bindConnectorsConsumers — contrato de campos con Connectors (.NET)', () => {
  it('oauth.refresh_failed.v1 crea la notificacion para CreatedByUserId', async () => {
    const { handlers, notifications } = setup();

    await defined(handlers.get('connectors.oauth.refresh_failed.v1'))(
      envelope('connectors.oauth.refresh_failed.v1', {
        AccountId: 'account-1',
        ConnectionId: 'conn-1',
        ProviderCode: 'Gmail',
        Reason: 'invalid_grant',
        ErrorCode: 'invalid_grant',
        FailedAtUtc: new Date().toISOString(),
        CreatedByUserId: 'connector-owner-1',
      }),
    );

    expect(notifications.createIfMissing).toHaveBeenCalledTimes(1);
    expect(defined(defined(vi.mocked(notifications.createIfMissing).mock.calls[0])[0]).userId).toBe('connector-owner-1');
  });

  it('watch.expired.v1 crea la notificacion para CreatedByUserId', async () => {
    const { handlers, notifications } = setup();

    await defined(handlers.get('connectors.watch.expired.v1'))(
      envelope('connectors.watch.expired.v1', {
        AccountId: 'account-2',
        SubscriptionId: 'sub-1',
        ProviderCode: 'Graph',
        FailureCount: 3,
        ExpiredAtUtc: new Date().toISOString(),
        CreatedByUserId: 'connector-owner-2',
      }),
    );

    expect(notifications.createIfMissing).toHaveBeenCalledTimes(1);
    expect(defined(defined(vi.mocked(notifications.createIfMissing).mock.calls[0])[0]).userId).toBe('connector-owner-2');
  });

  it('stores title and body keys with params', async () => {
    const { handlers, notifications } = setup();

    await handlers.get('connectors.oauth.refresh_failed.v1')?.(
      envelope('connectors.oauth.refresh_failed.v1', {
        AccountId: 'account-1',
        ProviderCode: 'Gmail',
        CreatedByUserId: 'connector-owner-1',
      }),
    );
    await handlers.get('connectors.watch.expired.v1')?.(
      envelope('connectors.watch.expired.v1', {
        AccountId: 'account-2',
        ProviderCode: 'Graph',
        CreatedByUserId: 'connector-owner-2',
      }),
    );

    const [refresh, expired] = vi.mocked(notifications.createIfMissing).mock.calls.map(([row]) => row.toSnapshot());
    expect(refresh).toMatchObject({
      titleKey: 'notif.connectors.oauth.refresh_failed.title',
      bodyKey: 'notif.connectors.oauth.refresh_failed.body',
      params: { providerCode: 'Gmail' },
    });
    expect(expired).toMatchObject({
      titleKey: 'notif.connectors.watch.expired.title',
      bodyKey: 'notif.connectors.watch.expired.body',
      params: { providerCode: 'Graph' },
    });
  });

  it('no crea ninguna notificacion si CreatedByUserId falta', async () => {
    const { handlers, notifications } = setup();

    await defined(handlers.get('connectors.oauth.refresh_failed.v1'))(
      envelope('connectors.oauth.refresh_failed.v1', {
        AccountId: 'account-3',
        ConnectionId: 'conn-2',
        ProviderCode: 'Gmail',
        Reason: 'invalid_grant',
        ErrorCode: 'invalid_grant',
        FailedAtUtc: new Date().toISOString(),
      }),
    );

    expect(notifications.createIfMissing).not.toHaveBeenCalled();
  });

  it('con inAppSource=Notification no registra los handlers (los crea Notification .NET)', () => {
    const { handlers } = setup('Notification');

    expect(handlers.has('connectors.oauth.refresh_failed.v1')).toBe(false);
    expect(handlers.has('connectors.watch.expired.v1')).toBe(false);
  });
});
