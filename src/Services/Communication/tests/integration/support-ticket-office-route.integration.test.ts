import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { SupportTicket } from '../../src/domain/support/support-ticket.js';
import { PrismaSupportTicketRepository } from '../../src/infrastructure/persistence/prisma-support-ticket-repository.js';

/** CG-11: bandeja de soporte de la oficina contra SQL Server real. Oficina y clientes propios de la prueba. */
const prisma = new PrismaClient();
const repository = new PrismaSupportTicketRepository(prisma);
const office = randomUUID();
const platform = randomUUID();
const mine = randomUUID();
const other = randomUUID();

function open(route: 'Office' | 'Platform', customerId: string, subject: string): SupportTicket {
  const ticket = SupportTicket.open({
    tenantId: office,
    agentTenantId: route === 'Office' ? office : platform,
    openedByUserId: randomUUID(),
    conversationId: randomUUID(),
    subject,
    route,
    customerId,
  });
  if (!ticket.isSuccess) throw new Error(ticket.error.code);
  return ticket.value;
}

beforeAll(async () => {
  await repository.save(open('Office', mine, 'Refund status'));
  await repository.save(open('Office', other, 'New address'));
  await repository.save(open('Platform', mine, 'The app crashes'));
});

afterAll(async () => {
  await prisma.supportTicket.deleteMany({ where: { TenantId: office } });
  await prisma.$disconnect();
});

describe('PrismaSupportTicketRepository office route (SQL real)', () => {
  it('keeps the route and the client of each request', async () => {
    const [row] = await repository.listForAgentTenant({ agentTenantId: platform, take: 5, skip: 0 });
    expect(row?.route).toBe('Platform');
    expect(row?.customerId?.toLowerCase()).toBe(mine);
  });

  it('the office inbox lists only office requests, narrowed to the staff member\'s clients', async () => {
    const filters = { route: 'Office' as const, customerIds: [mine] };
    const items = await repository.listForAgentTenant({ agentTenantId: office, take: 20, skip: 0, filters });
    const total = await repository.countForAgentTenant(office, null, false, null, filters);
    expect(items.map((item) => item.subject)).toEqual(['Refund status']);
    expect(total).toBe(1);

    const all = await repository.listForAgentTenant({ agentTenantId: office, take: 20, skip: 0, filters: { route: 'Office' } });
    expect(all.map((item) => item.subject).sort()).toEqual(['New address', 'Refund status']);
  });
});
