import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it, vi } from 'vitest';
import {
  bindInAppNotificationConsumers,
  parseInAppNotificationRequested,
} from '../../src/application/event-handlers/notification-inapp-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { InAppNotificationRepository } from '../../src/application/ports/in-app-notification-repository.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import { NotificationSocketEvents } from '../../src/contracts/socket/notification-socket-events.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import { defined } from '../helpers/defined.js';

const fixturePath = fileURLToPath(
  new URL(
    '../../../../BuildingBlocks/Messaging/Contracts/Fixtures/notification.inapp.requested.v1.json',
    import.meta.url,
  ),
);
const fixture = JSON.parse(readFileSync(fixturePath, 'utf8')) as Record<string, unknown>;

function setup(status: 'created' | 'updated' | 'duplicate' = 'created') {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  const notifications = {
    persist: vi.fn(async (notification) => ({
      status,
      notification: status === 'duplicate' ? null : notification.toSnapshot(),
    })),
    countUnread: vi.fn().mockResolvedValue(4),
    markUnread: vi.fn().mockResolvedValue(true),
    markManyRead: vi.fn().mockResolvedValue({ markedCount: 0, unreadCount: 0 }),
    markManyUnread: vi.fn().mockResolvedValue({ unmarkedCount: 0, unreadCount: 0 }),
    dismissMany: vi.fn().mockResolvedValue({ dismissedCount: 0, unreadCount: 0 }),
    countForUser: vi.fn().mockResolvedValue(4),
  } as InAppNotificationRepository;
  const emitter = { emitToUser: vi.fn() } as unknown as RealtimeEmitter;
  const publisher = { enqueue: vi.fn(async (_event: IntegrationEvent) => {}) };
  bindInAppNotificationConsumers((eventType, handler) => handlers.set(eventType, handler), {
    notifications,
    emitter,
    publisher,
  });
  return { handlers, notifications, emitter, publisher };
}

function envelope(payload: Record<string, unknown> = fixture): IncomingEnvelope {
  return {
    eventId: String(payload['EventId']),
    eventType: 'notification.inapp.requested.v1',
    tenantId: String(payload['TenantId']),
    correlationId: String(payload['CorrelationId']),
    occurredOnUtc: String(payload['OccurredOn']),
    payload,
  };
}

describe('notification.inapp.requested.v1', () => {
  it('acepta el golden JSON emitido por .NET', () => {
    const result = parseInAppNotificationRequested(fixture);

    expect(result.success).toBe(true);
  });

  it('persiste y emite una notificacion nueva', async () => {
    const { handlers, notifications, emitter } = setup();

    await defined(handlers.get('notification.inapp.requested.v1'))(envelope());

    expect(notifications.persist).toHaveBeenCalledTimes(1);
    expect(emitter.emitToUser).toHaveBeenCalledTimes(2);
    expect(defined(defined(vi.mocked(emitter.emitToUser).mock.calls[0])[0]).event).toBe(NotificationSocketEvents.Received);
  });

  it('emite notification.updated cuando agrupa una notificacion no leida', async () => {
    const { handlers, emitter } = setup('updated');

    await defined(handlers.get('notification.inapp.requested.v1'))(envelope());

    expect(defined(defined(vi.mocked(emitter.emitToUser).mock.calls[0])[0]).event).toBe(NotificationSocketEvents.Updated);
  });

  it('no reemite una entrega duplicada', async () => {
    const { handlers, emitter } = setup('duplicate');

    await defined(handlers.get('notification.inapp.requested.v1'))(envelope());

    expect(emitter.emitToUser).not.toHaveBeenCalled();
  });

  it('trunca strings largos en vez de rechazar el payload a DLQ', () => {
    const long = (n: number) => 'a'.repeat(n);
    const payload = {
      ...fixture,
      FallbackTitle: long(500),
      FallbackBody: long(2000),
      Kind: long(100),
      GroupKey: long(400),
    };

    const result = parseInAppNotificationRequested(payload);

    expect(result.success).toBe(true);
    if (!result.success) return;
    expect(result.data.fallbackTitle.length).toBe(200);
    expect(result.data.fallbackBody?.length).toBe(1000);
    expect(result.data.kind.length).toBe(64);
    expect(result.data.groupKey?.length).toBe(256);
  });

  it('un fallbackBody vacio cae a null (y el consumer usa fallbackTitle)', () => {
    const result = parseInAppNotificationRequested({ ...fixture, FallbackBody: '   ' });

    expect(result.success).toBe(true);
    if (!result.success) return;
    expect(result.data.fallbackBody ?? null).toBeNull();
  });

  it('parsea el formato real del cable (camelCase) emitido por Wolverine', () => {
    const camelCase = Object.fromEntries(
      Object.entries(fixture).map(([key, value]) => {
        const camelKey = key.charAt(0).toLowerCase() + key.slice(1);
        return [camelKey, value];
      }),
    );

    const result = parseInAppNotificationRequested(camelCase);

    expect(result.success).toBe(true);
    if (!result.success) return;
    expect(result.data.recipientUserId).toBe(fixture['RecipientUserId']);
    expect(result.data.kind).toBe(fixture['Kind']);
    expect(result.data.resourceType).toBe(fixture['ResourceType']);
    expect(result.data.action).toBe(fixture['Action']);
  });

  it('an invalid payload publishes a rejection and is not retried', async () => {
    const { handlers, notifications, emitter, publisher } = setup();
    const invalid = { ...fixture, Category: 'Gossip', Action: 'explode' };

    const handler = handlers.get('notification.inapp.requested.v1');
    if (!handler) throw new Error('handler not registered');

    // Resuelve sin lanzar: el runtime confirma el mensaje y no lo reintenta.
    await expect(handler(envelope(invalid))).resolves.toBeUndefined();

    expect(notifications.persist).not.toHaveBeenCalled();
    expect(emitter.emitToUser).not.toHaveBeenCalled();
    expect(publisher.enqueue).toHaveBeenCalledTimes(1);
    const rejection = publisher.enqueue.mock.calls[0]?.[0] as unknown as Record<string, unknown>;
    expect(rejection).toMatchObject({
      eventType: 'communication.notification.inapp_rejected.v1',
      tenantId: fixture['TenantId'],
      correlationId: fixture['CorrelationId'],
      sourceEventId: fixture['SourceEventId'],
      recipientUserId: fixture['RecipientUserId'],
      kind: fixture['Kind'],
      reason: 'InvalidPayload',
      detail: 'category,action',
    });
    expect(typeof rejection['eventId']).toBe('string');
    expect(Number.isNaN(Date.parse(String(rejection['occurredOnUtc'])))).toBe(false);
    // Sin el contenido rechazado.
    expect(JSON.stringify(rejection)).not.toContain('Gossip');
    expect(JSON.stringify(rejection)).not.toContain(String(fixture['FallbackTitle']));
  });

  it('a valid payload publishes no rejection', async () => {
    const { handlers, publisher } = setup();

    await handlers.get('notification.inapp.requested.v1')?.(envelope());

    expect(publisher.enqueue).not.toHaveBeenCalled();
  });
});

describe('notification.inapp.requested.v1 de campañas', () => {
  const tomorrow = () => new Date(Date.now() + 86_400_000).toISOString();
  const campaignPayload = (expiresAtUtc: string | null) => ({
    ...fixture,
    Kind: 'campaign.office_update',
    Category: 'Portal',
    ResourceType: 'campaign',
    ResourceContext: { campaignAction: 'Documents' },
    ExpiresAtUtc: expiresAtUtc,
  });
  const deliver = async (handlers: ReturnType<typeof setup>['handlers'], env: IncomingEnvelope) => {
    const handler = handlers.get('notification.inapp.requested.v1');
    if (!handler) throw new Error('handler not registered');
    await handler(env);
  };
  const persistedOf = (notifications: InAppNotificationRepository) => {
    const [call] = vi.mocked(notifications.persist).mock.calls;
    if (!call) throw new Error('nothing persisted');
    return call[0].toSnapshot();
  };

  it('keeps the expiry and the campaign button in the row', async () => {
    const { handlers, notifications } = setup();
    const expiresAtUtc = tomorrow();

    await deliver(handlers, envelope(campaignPayload(expiresAtUtc)));

    const persisted = persistedOf(notifications);
    expect(persisted.expiresAtUtc?.toISOString()).toBe(expiresAtUtc);
    expect(persisted.resourceContext).toEqual({ campaignAction: 'Documents' });
    expect(persisted.metadata['campaignAction']).toBe('Documents');
  });

  it('the socket DTO carries the expiry', async () => {
    const { handlers, emitter } = setup();
    const expiresAtUtc = tomorrow();

    await deliver(handlers, envelope(campaignPayload(expiresAtUtc)));

    const [call] = vi.mocked(emitter.emitToUser).mock.calls;
    const received = call?.[0].envelope as { payload: { expiresAtUtc: string } } | undefined;
    expect(received?.payload.expiresAtUtc).toBe(expiresAtUtc);
  });

  it('an already expired notice is neither stored nor emitted', async () => {
    const { handlers, notifications, emitter, publisher } = setup();

    await deliver(handlers, envelope(campaignPayload(new Date(Date.now() - 60_000).toISOString())));

    expect(notifications.persist).not.toHaveBeenCalled();
    expect(emitter.emitToUser).not.toHaveBeenCalled();
    expect(publisher.enqueue).not.toHaveBeenCalled();
  });

  it('without expiry the row never expires (current behavior)', async () => {
    const { handlers, notifications } = setup();

    await deliver(handlers, envelope());

    expect(persistedOf(notifications).expiresAtUtc ?? null).toBeNull();
  });
});
