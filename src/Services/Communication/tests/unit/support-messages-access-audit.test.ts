import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { registerSupportRoutes } from '../../src/api/http/routes/support.route.js';
import {
  claimSupportTicket,
  closeSupportTicket,
  escalateSupportTicket,
  reassignSupportTicket,
  reopenSupportTicket,
  resolveSupportTicket,
} from '../../src/application/use-cases/support-actions.js';
import { MessageKind } from '../../src/domain/conversations/message-kind.js';
import type { MessageSnapshot } from '../../src/domain/conversations/message.js';
import { configurePlatformBypass } from '../../src/domain/shared/permissions.js';
import { Result } from '../../src/domain/shared/result.js';
import { SupportTicket, type SupportTicketSnapshot } from '../../src/domain/support/support-ticket.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';

// Las acciones de soporte se sustituyen: aquí solo importa quién deja registro al terminar bien.
vi.mock('../../src/application/use-cases/support-actions.js', () => ({
  claimSupportTicket: vi.fn(),
  closeSupportTicket: vi.fn(),
  escalateSupportTicket: vi.fn(),
  reassignSupportTicket: vi.fn(),
  reopenSupportTicket: vi.fn(),
  resolveSupportTicket: vi.fn(),
}));

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const AGENT = 'communication.support.agent';
const SUPERVISE = 'platform.support.supervise';
const u = () => randomUUID();

interface Recorded {
  readonly operator: { userId: string; ip?: string | null };
  readonly action: Record<string, unknown>;
}

function ticketOf(overrides: Partial<SupportTicketSnapshot> = {}): SupportTicket {
  const now = new Date('2026-12-01T00:00:00.000Z');
  return SupportTicket.rehydrate({
    id: u(),
    tenantId: u(),
    agentTenantId: PLATFORM,
    openedByUserId: u(),
    assignedAgentId: u(),
    conversationId: u(),
    subject: 'Unable to upload a document',
    category: 'Technical',
    priority: 'High',
    status: 'Claimed',
    openedAtUtc: now,
    claimedAtUtc: now,
    resolvedAtUtc: null,
    closedAtUtc: null,
    updatedAtUtc: now,
    ...overrides,
  });
}

function messageOf(ticket: SupportTicket, senderId: string): MessageSnapshot {
  return {
    id: u(),
    conversationId: ticket.conversationId,
    tenantId: ticket.tenantId,
    senderId,
    senderDisplayName: 'Someone',
    kind: MessageKind.Text,
    body: 'Private conversation text',
    attachmentFileId: null,
    replyToMessageId: null,
    forwardedFromMessageId: null,
    isEdited: false,
    isDeleted: false,
    isPinned: false,
    pinnedAtUtc: null,
    pinnedByUserId: null,
    deletedAtUtc: null,
    createdAtUtc: new Date('2026-12-01T00:01:00.000Z'),
    editedAtUtc: null,
    audioDurationMs: null,
    audioWaveform: null,
  };
}

interface Actor {
  readonly userId: string;
  readonly tenantId: string;
  readonly actorType: string;
  readonly permissions: readonly string[];
}

async function harness(ticket: SupportTicket, actor: Actor) {
  const principal: AuthenticatedPrincipal = {
    ...actor,
    permissionVersion: 1,
    permissions: [],
    sessionId: undefined,
    jti: undefined,
    raw: {},
  };
  const records: Recorded[] = [];
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({
        userId: actor.userId,
        tenantId: actor.tenantId,
        actorType: actor.actorType,
        permissions: [...actor.permissions],
      }),
    ]),
    platform: { getPlatformTenantId: () => PLATFORM },
    supportTickets: { findById: async (id: string) => (id === ticket.id ? ticket : null) },
    conversations: {
      findById: async () => ({
        isParticipant: (userId: string) => userId === PLATFORM,
        historyVisibleFrom: () => null,
      }),
      listMessages: async () => [messageOf(ticket, ticket.openedByUserId), messageOf(ticket, PLATFORM)],
    },
    messages: { receiptsForOwnMessages: async () => new Map() },
    userDirectory: { findByUserId: async () => null, findByUserIds: async () => [] },
    operatorAudit: {
      record: vi.fn(async (operator: Recorded['operator'], action: Recorded['action']) => {
        records.push({ operator, action });
      }),
    },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  await registerSupportRoutes(app, container);
  await app.ready();
  const inject = async (method: 'GET' | 'POST', url: string, payload?: object) => {
    const response = await app.inject({
      method,
      url,
      remoteAddress: '198.51.100.23',
      ...(payload ? { payload } : {}),
    });
    await app.close();
    return response;
  };
  return { inject, records };
}

const platformAgent = (permissions: readonly string[] = [AGENT]): Actor => ({
  userId: u(),
  tenantId: PLATFORM,
  actorType: 'TenantEmployee',
  permissions,
});
const platformAdmin = (permissions: readonly string[] = [AGENT]): Actor => ({
  userId: u(),
  tenantId: PLATFORM,
  actorType: 'PlatformAdmin',
  permissions,
});

beforeEach(() => {
  // El operador se evalúa como cualquier usuario: sin esto, PlatformAdmin pasa todo (Legacy).
  configurePlatformBypass({ current: async () => 'Enforce', recordWouldDeny: () => undefined });
});

afterEach(() => {
  configurePlatformBypass(undefined);
  vi.clearAllMocks();
});

describe('GET /communication/support/:id/messages — who reads and what is recorded', () => {
  it('support messages read is audited', async () => {
    const agent = platformAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    const { inject, records } = await harness(ticket, agent);

    const response = await inject('GET', `/communication/support/${ticket.id}/messages`);

    expect(response.statusCode).toBe(200);
    expect(response.json().items).toHaveLength(2);
    expect(records).toHaveLength(1);
    expect(records[0]?.operator).toMatchObject({ userId: agent.userId, ip: '198.51.100.23' });
    expect(records[0]?.action).toEqual({
      action: 'communication.support_messages_read',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      isSensitiveRead: true,
      after: { messages: 2 },
    });
    expect(JSON.stringify(records)).not.toContain('Private conversation text');
  });

  it.each([
    ['an agent', platformAgent()],
    ['a PlatformAdmin', platformAdmin()],
  ])('unassigned agent without supervise cannot read ticket messages (%s)', async (_label, actor) => {
    const ticket = ticketOf({ assignedAgentId: u() });
    const { inject, records } = await harness(ticket, actor);

    const response = await inject('GET', `/communication/support/${ticket.id}/messages`);

    expect(response.statusCode).toBe(403);
    expect(response.json().code).toBe('Auth.Forbidden');
    expect(records).toHaveLength(1);
    expect(records[0]?.action).toEqual({
      action: 'communication.support_messages_read',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      outcome: 'Denied',
      isSensitiveRead: true,
    });
  });

  it('an agent with supervise reads a ticket assigned to someone else and it is recorded', async () => {
    const supervisor = platformAgent([AGENT, SUPERVISE]);
    const ticket = ticketOf({ assignedAgentId: u() });
    const { inject, records } = await harness(ticket, supervisor);

    const response = await inject('GET', `/communication/support/${ticket.id}/messages`);

    expect(response.statusCode).toBe(200);
    expect(records[0]?.operator.userId).toBe(supervisor.userId);
    expect(records[0]?.action).toMatchObject({
      action: 'communication.support_messages_read',
      after: { messages: 2 },
    });
  });

  it('an open unassigned ticket is readable by an agent (to decide whether to take it)', async () => {
    const agent = platformAgent();
    const ticket = ticketOf({ assignedAgentId: null, status: 'Open', claimedAtUtc: null });
    const { inject, records } = await harness(ticket, agent);

    const response = await inject('GET', `/communication/support/${ticket.id}/messages`);

    expect(response.statusCode).toBe(200);
    expect(records).toHaveLength(1);
  });

  it('the opener reads their own chat without a record', async () => {
    const ticket = ticketOf();
    const opener: Actor = {
      userId: ticket.openedByUserId,
      tenantId: ticket.tenantId,
      actorType: 'TenantAdmin',
      permissions: [],
    };
    const { inject, records } = await harness(ticket, opener);

    const response = await inject('GET', `/communication/support/${ticket.id}/messages`);

    expect(response.statusCode).toBe(200);
    expect(records).toEqual([]);
  });
});

describe('support actions done from the platform', () => {
  it.each([
    ['claim', 'claimed'],
    ['resolve', 'resolved'],
    ['reopen', 'reopened'],
    ['close', 'closed'],
  ] as const)('%s by a platform agent is recorded', async (verb, past) => {
    const agent = platformAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    vi.mocked(claimSupportTicket).mockResolvedValue(
      Result.ok({ ticketId: ticket.id, assignedAgentId: agent.userId }),
    );
    vi.mocked(resolveSupportTicket).mockResolvedValue(Result.ok({ ticketId: ticket.id }));
    vi.mocked(reopenSupportTicket).mockResolvedValue(Result.ok({ ticketId: ticket.id }));
    vi.mocked(closeSupportTicket).mockResolvedValue(Result.ok({ ticketId: ticket.id }));
    const { inject, records } = await harness(ticket, agent);

    const response = await inject('POST', `/communication/support/${ticket.id}/${verb}`, {
      reason: 'Free text that must not travel',
    });

    expect(response.statusCode).toBe(200);
    expect(records).toHaveLength(1);
    expect(records[0]?.action).toMatchObject({
      action: `communication.support_ticket_${past}`,
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
    });
    expect(JSON.stringify(records)).not.toContain('Free text');
  });

  it('reassign records the new agent by id', async () => {
    const admin = platformAdmin();
    const ticket = ticketOf();
    const newAgent = u();
    vi.mocked(reassignSupportTicket).mockResolvedValue(
      Result.ok({ ticketId: ticket.id, newAgentId: newAgent }),
    );
    const { inject, records } = await harness(ticket, admin);

    const response = await inject('POST', `/communication/support/${ticket.id}/reassign`, {
      newAgentUserId: newAgent,
    });

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toMatchObject({
      action: 'communication.support_ticket_reassigned',
      after: { assignedAgentId: newAgent },
    });
  });

  it('escalate records the priority before and after', async () => {
    const admin = platformAdmin();
    const ticket = ticketOf();
    vi.mocked(escalateSupportTicket).mockResolvedValue(
      Result.ok({ ticketId: ticket.id, previousPriority: 'High', newPriority: 'Urgent' }),
    );
    const { inject, records } = await harness(ticket, admin);

    const response = await inject('POST', `/communication/support/${ticket.id}/escalate`, {
      newPriority: 'Urgent',
    });

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toMatchObject({
      action: 'communication.support_ticket_escalated',
      before: { priority: 'High' },
      after: { priority: 'Urgent' },
    });
  });

  it('the office closing its own ticket leaves no record', async () => {
    const ticket = ticketOf();
    vi.mocked(closeSupportTicket).mockResolvedValue(Result.ok({ ticketId: ticket.id }));
    const { inject, records } = await harness(ticket, {
      userId: ticket.openedByUserId,
      tenantId: ticket.tenantId,
      actorType: 'TenantAdmin',
      permissions: [],
    });

    const response = await inject('POST', `/communication/support/${ticket.id}/close`);

    expect(response.statusCode).toBe(200);
    expect(records).toEqual([]);
  });
});
