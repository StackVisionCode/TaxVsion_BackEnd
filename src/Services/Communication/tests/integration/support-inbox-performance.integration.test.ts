import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { appendFileSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { PrismaClient } from '@prisma/client';
import { PrismaSupportTicketRepository } from '../../src/infrastructure/persistence/prisma-support-ticket-repository.js';
import { defined } from '../helpers/defined.js';

/**
 * V2-F9-L02 (PA-F10-03): bandeja de soporte de la consola con 50 000 tickets sintéticos (2 000 oficinas, 30 agentes,
 * 70 % cerrados) bajo una oficina de agentes propia de la prueba, que se borra al terminar. Nunca datos reales.
 */
const prisma = new PrismaClient();
const repository = new PrismaSupportTicketRepository(prisma);
const agentTenantId = randomUUID();
const offices = Array.from({ length: 2_000 }, () => randomUUID());
const agents = Array.from({ length: 30 }, () => randomUUID());
const tickets = 50_000;
const budgetMs = 1_000;
const newest = new Date('2026-12-01T00:00:00Z').getTime();
const statuses = ['Open', 'Claimed', 'WaitingCustomer', 'WaitingAgent', 'Resolved'] as const;
const priorities = ['Low', 'Normal', 'High', 'Urgent'] as const;
const categories = ['Billing', 'Technical', 'Account', 'Other'] as const;

function row(i: number) {
  const status = i % 10 < 7 ? 'Closed' : defined(statuses[Math.floor(i / 10) % statuses.length]);
  const assigned = status === 'Open' ? null : defined(agents[Math.floor(i / 3) % agents.length]);
  const openedAt = new Date(newest - i * 10 * 60_000);
  return {
    TenantId: defined(offices[i % offices.length]),
    AgentTenantId: agentTenantId,
    OpenedByUserId: randomUUID(),
    AssignedAgentId: assigned,
    ConversationId: randomUUID(),
    Subject: `Synthetic ticket ${i} about form ${i % 97}`,
    Category: defined(categories[i % categories.length]),
    Priority: defined(priorities[i % priorities.length]),
    Status: status,
    OpenedAtUtc: openedAt,
    ClaimedAtUtc: assigned ? openedAt : null,
    ClosedAtUtc: status === 'Closed' ? openedAt : null,
  };
}

async function median(listing: string, scenario: string, run: () => Promise<void>): Promise<number> {
  await run();
  const samples: number[] = [];
  for (let i = 0; i < 5; i++) {
    const started = performance.now();
    await run();
    samples.push(performance.now() - started);
  }
  samples.sort((a, b) => a - b);
  const value = defined(samples[2]);
  const dir = process.env['PLATFORM_PERF_REPORT_DIR'];
  if (dir) {
    mkdirSync(dir, { recursive: true });
    appendFileSync(
      join(dir, 'platform-performance.csv'),
      `Communication;${listing};${scenario};${value.toFixed(1)};${defined(samples[4]).toFixed(1)}\n`,
    );
  }
  return value;
}

beforeAll(async () => {
  for (let start = 0; start < tickets; start += 100) {
    await prisma.supportTicket.createMany({
      data: Array.from({ length: 100 }, (_, k) => row(start + k)),
    });
  }
}, 600_000);

afterAll(async () => {
  await prisma.supportTicket.deleteMany({ where: { AgentTenantId: agentTenantId } });
  await prisma.$disconnect();
}, 600_000);

describe('Support inbox performance (SQL real, datos sintéticos)', () => {
  it('the agent inbox stays fast with fifty thousand tickets', async () => {
    const scenarios: Array<[string, Parameters<PrismaSupportTicketRepository['listForAgentTenant']>[0]]> = [
      ['supervisor, abiertos', { agentTenantId, take: 50, skip: 0 }],
      ['supervisor, con cerrados, página 100', { agentTenantId, take: 50, skip: 4_950, includeClosed: true }],
      [
        'agente sin supervisión',
        { agentTenantId, take: 50, skip: 0, visibleToAgentUserId: defined(agents[3]) },
      ],
      ['asignados a mí', { agentTenantId, take: 50, skip: 0, assignedAgentId: defined(agents[5]) }],
      [
        'oficina',
        {
          agentTenantId,
          take: 50,
          skip: 0,
          includeClosed: true,
          filters: { tenantId: defined(offices[42]) },
        },
      ],
      [
        'texto + prioridad',
        { agentTenantId, take: 50, skip: 0, filters: { q: 'form 13', priority: 'Urgent' } },
      ],
    ];

    const slow: string[] = [];
    for (const [name, input] of scenarios) {
      const value = await median('GET /communication/support', name, async () => {
        const [items, total] = await Promise.all([
          repository.listForAgentTenant(input),
          repository.countForAgentTenant(
            input.agentTenantId,
            input.assignedAgentId,
            input.includeClosed ?? false,
            input.visibleToAgentUserId,
            input.filters,
          ),
        ]);
        expect(items.length).toBeGreaterThan(0);
        expect(total).toBeGreaterThan(0);
      });
      if (value > budgetMs) slow.push(`${name}: ${value.toFixed(0)} ms`);
    }

    expect(slow).toEqual([]);
  }, 600_000);
});
