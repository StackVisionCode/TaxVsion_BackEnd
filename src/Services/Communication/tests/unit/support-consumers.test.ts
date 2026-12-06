import { describe, expect, it, vi } from 'vitest';
import { bindSupportConsumers } from '../../src/application/event-handlers/support-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { AnalyticsRepository } from '../../src/application/ports/analytics-repository.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import type { SupportTicketRepository } from '../../src/application/ports/support-ticket-repository.js';
import type { NotificationRepository } from '../../src/application/ports/notification-repository.js';
import type {
  UserPermissionsProjectionRepository,
  UserPermissionsProjectionSnapshot,
} from '../../src/application/ports/user-permissions-projection-repository.js';
import { SupportSocketEvents } from '../../src/contracts/socket/support-socket-events.js';
import { SupportTicket } from '../../src/domain/support/support-ticket.js';
import type { Notification, NotificationSnapshot } from '../../src/domain/notifications/notification.js';
import { defined } from '../helpers/defined.js';

function setup(inAppSource: 'Communication' | 'Notification' = 'Communication') {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  const register = (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => {
    handlers.set(eventType, handler);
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
  const supportTickets: SupportTicketRepository = {
    save: vi.fn(),
    findById: vi.fn(),
    findManyForAgentTenant: vi.fn(),
    listForCustomer: vi.fn(),
    countForCustomer: vi.fn(),
    listForAgentTenant: vi.fn(),
    countForAgentTenant: vi.fn(),
    summarizeForAgentTenant: vi.fn(),
  };
  const analytics: AnalyticsRepository = {
    hasAnyDay: vi.fn().mockResolvedValue(false),
    incrementCounters: vi.fn().mockResolvedValue(undefined),
    listForRange: vi.fn().mockResolvedValue([]),
    raisePeaks: vi.fn().mockResolvedValue(undefined),
    listAllForRange: vi.fn().mockResolvedValue([]),
    purgeBefore: vi.fn().mockResolvedValue(0),
  };
  const notifications: NotificationRepository = {
    createIfMissing: vi.fn().mockResolvedValue(true),
    findById: vi.fn(),
    markRead: vi.fn().mockResolvedValue(true),
    dismiss: vi.fn().mockResolvedValue(true),
    markAllRead: vi.fn().mockResolvedValue({ markedCount: 0, unreadCount: 0 }),
    listForUser: vi.fn().mockResolvedValue([]),
    countUnread: vi.fn().mockResolvedValue(1),
    markUnread: vi.fn().mockResolvedValue(true),
    markManyRead: vi.fn().mockResolvedValue({ markedCount: 0, unreadCount: 0 }),
    markManyUnread: vi.fn().mockResolvedValue({ unmarkedCount: 0, unreadCount: 0 }),
    dismissMany: vi.fn().mockResolvedValue({ dismissedCount: 0, unreadCount: 0 }),
    countForUser: vi.fn().mockResolvedValue(1),
    listSinceForUser: vi.fn().mockResolvedValue([]),
  };
  const userPermissions: UserPermissionsProjectionRepository = {
    upsert: vi.fn(),
    upsertIdentityPreservingPermissions: vi.fn(),
    findByUserId: vi.fn(),
    findActiveByTenantAndPermission: vi.fn().mockResolvedValue([agentPermissions('agent-1')]),
    findActiveSupportRecipients: vi.fn().mockResolvedValue([agentPermissions('agent-1')]),
    markInactive: vi.fn(),
    markActive: vi.fn(),
    findActiveByTenantAndRoleId: vi.fn().mockResolvedValue([]),
  };

  bindSupportConsumers(register, {
    emitter,
    supportTickets,
    analytics,
    notifications,
    userPermissions,
    inAppSource,
  });
  return { handlers, emitter, supportTickets, analytics, notifications, userPermissions };
}

function envelope(eventType: string, payload: Record<string, unknown>): IncomingEnvelope {
  return {
    eventId: 'evt-1',
    eventType,
    tenantId: 'tenant-office',
    correlationId: 'corr-1',
    occurredOnUtc: '2026-10-02T04:00:00.000Z',
    payload,
  };
}

function openedEnvelope(): IncomingEnvelope {
  return envelope('communication.support.opened.v1', {
    TicketId: 'ticket-1',
    AgentTenantId: 'tenant-platform',
    SupportRecipientUserIds: ['agent-1'],
    OpenedByUserId: 'user-office',
    ConversationId: 'conversation-1',
    Subject: 'App Mobile',
    Category: 'Technical',
    Priority: 'Normal',
  });
}

// Abre un ticket y devuelve la fila creada para el agente.
async function openTicketSnapshot(): Promise<NotificationSnapshot | undefined> {
  const { handlers, notifications } = setup();
  await handlers.get('communication.support.opened.v1')?.(openedEnvelope());
  return vi.mocked(notifications.createIfMissing).mock.calls[0]?.[0]?.toSnapshot();
}

function supportTicket() {
  const result = SupportTicket.open({
    tenantId: 'tenant-office',
    agentTenantId: 'tenant-platform',
    openedByUserId: 'user-office',
    conversationId: 'conversation-1',
    subject: 'App Mobile',
    category: 'Technical',
    priority: 'Normal',
    now: new Date('2026-10-02T04:00:00.000Z'),
  });
  if (!result.isSuccess) throw new Error(result.error.message);
  return result.value;
}

function agentPermissions(userId: string): UserPermissionsProjectionSnapshot {
  return {
    userId,
    tenantId: 'tenant-platform',
    permissions: ['communication.support.agent'],
    permissionVersion: 1,
    roleIds: [],
    actorType: 'PlatformAdmin',
    isActive: true,
    updatedAtUtc: new Date('2026-10-02T04:00:00.000Z'),
  };
}

describe('bindSupportConsumers', () => {
  it('a support message marks the ticket for the agents without the text', async () => {
    const { handlers, emitter } = setup();

    await defined(handlers.get('communication.support.message_added.v1'))(
      envelope('communication.support.message_added.v1', {
        TicketId: 'ticket-1',
        MessageId: 'message-1',
        SenderUserId: 'user-office',
        SenderRole: 'Customer',
        SentAtUtc: '2026-10-02T04:01:00.000Z',
        ConversationId: 'conversation-1',
        AgentTenantId: 'tenant-platform',
        OpenedByUserId: 'user-office',
        AssignedAgentId: null,
        SupportRecipientUserIds: ['agent-1'],
      }),
    );

    expect(emitter.emitToTenantStaff).toHaveBeenCalledTimes(1);
    const call = defined(vi.mocked(emitter.emitToTenantStaff).mock.calls[0])[0];
    expect(call.tenantId).toBe('tenant-platform');
    expect(call.event).toBe(SupportSocketEvents.TicketMessage);
    expect(call.envelope.payload).toEqual({
      ticketId: 'ticket-1',
      conversationId: 'conversation-1',
      senderRole: 'Customer',
      sentAtUtc: '2026-10-02T04:01:00.000Z',
      assignedAgentId: null,
    });
  });

  it('traduce ticket opened a socket event para staff del tenant plataforma y oficina', async () => {
    const { handlers, emitter, analytics, notifications, userPermissions } = setup();

    await defined(handlers.get('communication.support.opened.v1'))(
      envelope('communication.support.opened.v1', {
        TicketId: 'ticket-1',
        AgentTenantId: 'tenant-platform',
        SupportRecipientUserIds: ['agent-1'],
        OpenedByUserId: 'user-office',
        ConversationId: 'conversation-1',
        Subject: 'App Mobile',
        Category: 'Technical',
        Priority: 'Normal',
      }),
    );

    expect(emitter.emitToTenantStaff).toHaveBeenCalledTimes(2);
    const platformCall = defined(defined(vi.mocked(emitter.emitToTenantStaff).mock.calls[0])[0]);
    expect(platformCall.tenantId).toBe('tenant-platform');
    expect(platformCall.event).toBe(SupportSocketEvents.TicketOpened);
    expect(platformCall.envelope.payload).toEqual(
      expect.objectContaining({
        ticketId: 'ticket-1',
        tenantId: 'tenant-office',
        agentTenantId: 'tenant-platform',
        changeType: 'opened',
      }),
    );
    expect(analytics.incrementCounters).toHaveBeenCalledWith({
      tenantId: 'tenant-office',
      day: '2026-10-02',
      increments: {
        supportTicketsOpened: 1,
      },
    });
    expect(userPermissions.findActiveSupportRecipients).not.toHaveBeenCalled();
    expect(notifications.createIfMissing).toHaveBeenCalledTimes(1);
    const created = defined(vi.mocked(notifications.createIfMissing).mock.calls[0])[0] as Notification;
    const snapshot = created.toSnapshot() as NotificationSnapshot;
    expect(snapshot.tenantId).toBe('tenant-platform');
    expect(snapshot.userId).toBe('agent-1');
    expect(emitter.emitToUser).toHaveBeenCalledWith(
      expect.objectContaining({
        tenantId: 'tenant-platform',
        userId: 'agent-1',
        event: 'notification.received',
      }),
    );
  });

  it('uses the catalog kind', async () => {
    const snapshot = await openTicketSnapshot();
    expect(snapshot?.kind).toBe('communication.support.opened');
  });

  it('stores title and body keys with params', async () => {
    const snapshot = await openTicketSnapshot();
    expect(snapshot?.titleKey).toBe('notif.communication.support.opened.title');
    expect(snapshot?.bodyKey).toBe('notif.communication.support.opened.body');
    expect(snapshot?.params).toEqual({ subject: 'App Mobile', priority: 'Normal', category: 'Technical' });
    // El texto guardado sigue siendo el respaldo en inglés.
    expect(snapshot?.title).toBe('New support ticket: App Mobile');
  });

  it('con inAppSource=Notification emite realtime pero no crea la fila (la crea Notification .NET)', async () => {
    const { handlers, emitter, notifications } = setup('Notification');

    await defined(handlers.get('communication.support.opened.v1'))(
      envelope('communication.support.opened.v1', {
        TicketId: 'ticket-9',
        AgentTenantId: 'tenant-platform',
        SupportRecipientUserIds: ['agent-1'],
        OpenedByUserId: 'user-office',
        ConversationId: 'conversation-1',
        Subject: 'App Mobile',
        Category: 'Technical',
        Priority: 'Normal',
      }),
    );

    expect(emitter.emitToTenantStaff).toHaveBeenCalledTimes(2);
    expect(notifications.createIfMissing).not.toHaveBeenCalled();
  });

  it('usa fallback de proyeccion para eventos opened legacy sin destinatarios explicitos', async () => {
    const { handlers, notifications, userPermissions } = setup();

    await defined(handlers.get('communication.support.opened.v1'))(
      envelope('communication.support.opened.v1', {
        TicketId: 'ticket-1',
        AgentTenantId: 'tenant-platform',
        OpenedByUserId: 'user-office',
        ConversationId: 'conversation-1',
        Subject: 'App Mobile',
        Category: 'Technical',
        Priority: 'Normal',
      }),
    );

    expect(userPermissions.findActiveSupportRecipients).toHaveBeenCalledWith(
      'tenant-platform',
      'communication.support.agent',
    );
    expect(notifications.createIfMissing).toHaveBeenCalledTimes(1);
  });

  it('emite changed y el evento especifico cuando un ticket cambia', async () => {
    const { handlers, emitter, supportTickets } = setup();
    vi.mocked(supportTickets.findById).mockResolvedValue(supportTicket());

    await defined(handlers.get('communication.support.claimed.v1'))(
      envelope('communication.support.claimed.v1', {
        TicketId: 'ticket-1',
        AssignedAgentId: 'agent-1',
      }),
    );

    const events = vi.mocked(emitter.emitToTenantStaff).mock.calls.map((call) => defined(call[0]).event);
    expect(events).toContain(SupportSocketEvents.TicketClaimed);
    expect(events).toContain(SupportSocketEvents.TicketChanged);
    expect(emitter.emitToTenant).not.toHaveBeenCalled();
  });

  it('actualiza analytics cuando un ticket se resuelve', async () => {
    const { handlers, analytics, supportTickets } = setup();
    vi.mocked(supportTickets.findById).mockResolvedValue(supportTicket());

    await defined(handlers.get('communication.support.resolved.v1'))(
      envelope('communication.support.resolved.v1', {
        TicketId: 'ticket-1',
        ResolvedByUserId: 'agent-1',
      }),
    );

    expect(analytics.incrementCounters).toHaveBeenCalledWith({
      tenantId: 'tenant-office',
      day: '2026-10-02',
      increments: {
        supportTicketsResolved: 1,
      },
    });
  });
});
