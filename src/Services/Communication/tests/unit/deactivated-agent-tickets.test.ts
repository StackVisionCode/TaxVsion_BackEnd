import { randomUUID as u } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { bindAuthConsumers } from '../../src/application/event-handlers/auth-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import type { SupportTicketRepository } from '../../src/application/ports/support-ticket-repository.js';
import { SupportTicket, type SupportTicketSnapshot } from '../../src/domain/support/support-ticket.js';
import { defined } from '../helpers/defined.js';

// V2-F1-L11: al desactivar a un operador agente, sus tickets abiertos vuelven a la cola sin agente.
const platformTenant = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const officeTenant = u();

class MemoryTickets implements SupportTicketRepository {
  readonly rows = new Map<string, SupportTicketSnapshot>();
  async save(t: SupportTicket): Promise<void> {
    this.rows.set(t.id, t.toSnapshot());
  }
  async findById(id: string): Promise<SupportTicket | null> {
    const s = this.rows.get(id);
    return s ? SupportTicket.rehydrate(s) : null;
  }
  async findManyForAgentTenant(): Promise<SupportTicket[]> {
    return [];
  }
  async listForCustomer(): Promise<SupportTicketSnapshot[]> {
    return [];
  }
  async countForCustomer() {
    return 0;
  }
  async listForAgentTenant(input: {
    agentTenantId: string;
    assignedAgentId?: string | null;
    take: number;
    skip: number;
  }) {
    return [...this.rows.values()]
      .filter((s) => s.agentTenantId === input.agentTenantId && s.assignedAgentId === input.assignedAgentId)
      .slice(input.skip, input.skip + input.take);
  }
  async countForAgentTenant() {
    return 0;
  }
  async summarizeForAgentTenant() {
    return [];
  }
}

function harness() {
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  const tickets = new MemoryTickets();
  const listForAgentTenant = vi.spyOn(tickets, 'listForAgentTenant');
  // Sin chat cargado: el ticket se libera igual y no hay mensaje de sistema que escribir.
  const conversations = { findById: vi.fn().mockResolvedValue(null) } as unknown as ConversationRepository;
  bindAuthConsumers((type, handler) => handlers.set(type, handler), {
    userPermissions: { markInactive: vi.fn() } as never,
    userDirectory: { markInactive: vi.fn() } as never,
    rolePermissions: {} as never,
    customerPortalAccounts: { markInactiveByUserId: vi.fn() } as never,
    supportHandover: { platformTenantId: platformTenant, supportTickets: tickets, conversations },
  });
  const deactivate = (tenantId: string, userId: string) =>
    defined(handlers.get('auth.user.deactivated.v1'))({
      eventId: u(),
      eventType: 'auth.user.deactivated.v1',
      tenantId,
      correlationId: u(),
      occurredOnUtc: new Date().toISOString(),
      payload: { UserId: userId, TenantId: tenantId },
    } as IncomingEnvelope);
  return { tickets, listForAgentTenant, deactivate };
}

async function claimedTicket(tickets: MemoryTickets, agent: string): Promise<string> {
  const opened = SupportTicket.open({
    tenantId: officeTenant,
    agentTenantId: platformTenant,
    openedByUserId: u(),
    conversationId: u(),
    subject: 'Help',
  });
  if (!opened.isSuccess) throw new Error(opened.error.message);
  const ticket = opened.value;
  ticket.claim({ agentUserId: agent });
  await tickets.save(ticket);
  return ticket.id;
}

describe('deactivated agent tickets', () => {
  it('deactivated agent tickets return to the queue', async () => {
    const h = harness();
    const agent = u();
    const ticketId = await claimedTicket(h.tickets, agent);

    await h.deactivate(platformTenant, agent);

    const released = defined(h.tickets.rows.get(ticketId));
    expect(released.status).toBe('Open');
    expect(released.assignedAgentId).toBeNull();
  });

  it('the same event twice is harmless', async () => {
    const h = harness();
    const agent = u();
    const ticketId = await claimedTicket(h.tickets, agent);
    const other = u();
    await h.deactivate(platformTenant, agent);
    const reclaimed = defined(await h.tickets.findById(ticketId));
    reclaimed.claim({ agentUserId: other });
    await h.tickets.save(reclaimed);

    await h.deactivate(platformTenant, agent);

    expect(defined(h.tickets.rows.get(ticketId)).assignedAgentId).toBe(other);
  });

  it('office users do not touch support tickets', async () => {
    const h = harness();

    await h.deactivate(officeTenant, u());

    expect(h.listForAgentTenant).not.toHaveBeenCalled();
  });
});
