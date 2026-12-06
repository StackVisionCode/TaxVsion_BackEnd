import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { authorizeSupportChatJoin } from '../../src/application/use-cases/support-chat-access.js';
import { SupportTicket, type SupportTicketSnapshot } from '../../src/domain/support/support-ticket.js';

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const u = () => randomUUID();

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

function deps(ticket: SupportTicket) {
  const record = vi.fn(async () => undefined);
  return {
    record,
    deps: {
      supportTickets: { findById: async (id: string) => (id === ticket.id ? ticket : null) },
      operatorAudit: { record },
    },
  };
}

const agent = (userId = u(), canSupervise = false) => ({
  userId,
  tenantId: PLATFORM,
  hasAgentPermission: true,
  canSupervise,
  isPlatformSide: true,
  ip: '198.51.100.9',
  correlationId: 'sock-1',
});

describe('support.agent.join (live chat of a ticket)', () => {
  it('an agent without supervise cannot join the live chat of a ticket assigned to someone else', async () => {
    const ticket = ticketOf();
    const { deps: d, record } = deps(ticket);

    const result = await authorizeSupportChatJoin({ ticketId: ticket.id, actor: agent() }, d);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Auth.Forbidden');
    expect(record).toHaveBeenCalledWith(
      expect.objectContaining({ ip: '198.51.100.9' }),
      expect.objectContaining({ action: 'communication.support_chat_joined', outcome: 'Denied', isSensitiveRead: true }),
    );
  });

  it('a supervisor joins any live chat and the join is recorded', async () => {
    const ticket = ticketOf();
    const { deps: d, record } = deps(ticket);
    const supervisor = agent(u(), true);

    const result = await authorizeSupportChatJoin({ ticketId: ticket.id, actor: supervisor }, d);

    expect(result.isSuccess && result.value.room).toBe(`t:${ticket.tenantId}:c:${ticket.conversationId}`);
    expect(record).toHaveBeenCalledWith(expect.objectContaining({ userId: supervisor.userId }), {
      action: 'communication.support_chat_joined',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      isSensitiveRead: true,
    });
  });

  it('the assigned agent joins its own ticket and the join is recorded', async () => {
    const mine = agent();
    const ticket = ticketOf({ assignedAgentId: mine.userId });
    const { deps: d, record } = deps(ticket);

    const result = await authorizeSupportChatJoin({ ticketId: ticket.id, actor: mine }, d);

    expect(result.isSuccess).toBe(true);
    expect(record).toHaveBeenCalledTimes(1);
  });

  it('an unknown ticket answers NotFound without a record', async () => {
    const { deps: d, record } = deps(ticketOf());

    const result = await authorizeSupportChatJoin({ ticketId: u(), actor: agent() }, d);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Support.NotFound');
    expect(record).not.toHaveBeenCalled();
  });
});
