import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { SupportTicket } from '../../src/domain/support/support-ticket.js';
import { PrismaSupportTicketRepository } from '../../src/infrastructure/persistence/prisma-support-ticket-repository.js';

/** Bandeja del agente con filtros en el servidor, contra SQL Server real. Oficina de agentes propia de la prueba. */
const prisma = new PrismaClient();
const repository = new PrismaSupportTicketRepository(prisma);
const agentTenantId = randomUUID();
const office = randomUUID();
const otherOffice = randomUUID();
const agent = randomUUID();

function open(tenantId: string, subject: string, priority: 'Normal' | 'Urgent' = 'Normal'): SupportTicket {
  const ticket = SupportTicket.open({
    tenantId,
    agentTenantId,
    openedByUserId: randomUUID(),
    conversationId: randomUUID(),
    subject,
    priority,
  });
  if (!ticket.isSuccess) throw new Error(ticket.error.code);
  return ticket.value;
}

beforeAll(async () => {
  const claimed = open(office, 'Cannot upload my W-2', 'Urgent');
  claimed.claim({ agentUserId: agent });
  await repository.save(claimed);
  await repository.save(open(office, 'Billing question'));
  await repository.save(open(otherOffice, 'Cannot upload a 1099', 'Urgent'));
});

afterAll(async () => {
  await prisma.supportTicket.deleteMany({ where: { AgentTenantId: agentTenantId } });
  await prisma.$disconnect();
});

describe('PrismaSupportTicketRepository agent filters (SQL real)', () => {
  it('ticket filters by tenant return only that office', async () => {
    const items = await repository.listForAgentTenant({ agentTenantId, take: 20, skip: 0, filters: { tenantId: office } });
    const total = await repository.countForAgentTenant(agentTenantId, null, false, null, { tenantId: office });

    expect(items).toHaveLength(2);
    expect(items.every((item) => item.tenantId === office)).toBe(true);
    expect(total).toBe(2);
  });

  it('subject text and priority narrow across offices; the agent scope is never widened', async () => {
    const byText = await repository.listForAgentTenant({
      agentTenantId,
      take: 20,
      skip: 0,
      filters: { q: 'upload', priority: 'Urgent' },
    });
    expect(byText.map((item) => item.subject).sort()).toEqual(['Cannot upload a 1099', 'Cannot upload my W-2']);

    // Otro agente sin supervisión: solo la cola sin asignar, aunque pida el ticket reclamado por otro.
    const otherAgent = await repository.listForAgentTenant({
      agentTenantId,
      visibleToAgentUserId: randomUUID(),
      take: 20,
      skip: 0,
      filters: { tenantId: office },
    });
    expect(otherAgent.map((item) => item.subject)).toEqual(['Billing question']);
  });

  it('the overview counts group live tickets and keep the agent visibility', async () => {
    const all = await repository.summarizeForAgentTenant({ agentTenantId });
    const total = (rows: typeof all) => rows.reduce((sum, row) => sum + row.count, 0);

    expect(total(all)).toBe(3);
    expect(total(all.filter((row) => row.priority === 'Urgent'))).toBe(2);
    expect(total(all.filter((row) => row.assignedAgentId?.toLowerCase() === agent))).toBe(1);

    // Otro agente solo cuenta la cola sin asignar.
    const other = await repository.summarizeForAgentTenant({ agentTenantId, visibleToAgentUserId: randomUUID() });
    expect(total(other)).toBe(2);
    expect(other.every((row) => row.assignedAgentId === null)).toBe(true);
  });
});
