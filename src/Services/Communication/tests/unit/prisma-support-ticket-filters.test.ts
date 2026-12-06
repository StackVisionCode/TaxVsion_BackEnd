import type { PrismaClient } from '@prisma/client';
import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { PrismaSupportTicketRepository } from '../../src/infrastructure/persistence/prisma-support-ticket-repository.js';

const u = () => randomUUID();

function repo() {
  const findMany = vi.fn(async () => []);
  const count = vi.fn(async () => 0);
  const groupBy = vi.fn(async () => [
    { Status: 'Claimed', Priority: 'Urgent', AssignedAgentId: 'A1', _count: { _all: 2 } },
  ]);
  const prisma = { supportTicket: { findMany, count, groupBy } } as unknown as PrismaClient;
  return { repository: new PrismaSupportTicketRepository(prisma), findMany, count, groupBy };
}

describe('PrismaSupportTicketRepository agent filters', () => {
  it('narrows the agent list and its count to the filtered office inside the agent scope', async () => {
    const { repository, findMany, count } = repo();
    const agentTenantId = u();
    const agent = u();
    const office = u();
    const from = new Date('2026-11-01T00:00:00.000Z');
    const to = new Date('2026-12-01T00:00:00.000Z');
    const filters = {
      tenantId: office,
      status: 'Claimed' as const,
      priority: 'Urgent' as const,
      category: 'Billing' as const,
      assignedAgentUserId: agent,
      q: 'upload',
      fromUtc: from,
      toUtc: to,
    };

    await repository.listForAgentTenant({ agentTenantId, visibleToAgentUserId: agent, take: 20, skip: 0, filters });
    await repository.countForAgentTenant(agentTenantId, null, false, agent, filters);

    const expected = {
      AgentTenantId: agentTenantId,
      // La visibilidad del agente se conserva: el filtro nunca la amplía.
      OR: [{ AssignedAgentId: agent }, { AssignedAgentId: null, Status: 'Open' }],
      AND: [
        { TenantId: office },
        { Status: 'Claimed' },
        { Priority: 'Urgent' },
        { Category: 'Billing' },
        { AssignedAgentId: agent },
        { Subject: { contains: 'upload' } },
        { OpenedAtUtc: { gte: from } },
        { OpenedAtUtc: { lt: to } },
      ],
    };
    expect(findMany).toHaveBeenCalledWith(expect.objectContaining({ where: { ...expected, Status: { notIn: ['Closed'] } } }));
    expect(count).toHaveBeenCalledWith({ where: { ...expected, Status: { notIn: ['Closed'] } } });
  });

  it('without filters the where stays as before', async () => {
    const { repository, findMany } = repo();
    const agentTenantId = u();

    await repository.listForAgentTenant({ agentTenantId, take: 20, skip: 0, includeClosed: true });

    expect(findMany).toHaveBeenCalledWith(expect.objectContaining({ where: { AgentTenantId: agentTenantId } }));
  });

  it('the counts come from one grouped query over live tickets inside the agent visibility', async () => {
    const { repository, groupBy } = repo();
    const agentTenantId = u();
    const agent = u();

    const rows = await repository.summarizeForAgentTenant({ agentTenantId, visibleToAgentUserId: agent });

    expect(groupBy).toHaveBeenCalledTimes(1);
    expect(groupBy).toHaveBeenCalledWith({
      by: ['Status', 'Priority', 'AssignedAgentId'],
      where: {
        AgentTenantId: agentTenantId,
        OR: [{ AssignedAgentId: agent }, { AssignedAgentId: null, Status: 'Open' }],
        Status: { notIn: ['Resolved', 'Closed'] },
      },
      _count: { _all: true },
    });
    expect(rows).toEqual([{ status: 'Claimed', priority: 'Urgent', assignedAgentId: 'A1', count: 2 }]);
  });
});
