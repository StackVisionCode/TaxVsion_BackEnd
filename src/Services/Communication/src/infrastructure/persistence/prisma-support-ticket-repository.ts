import type { PrismaClient } from '@prisma/client';
import { SupportTicket, type SupportTicketSnapshot } from '../../domain/support/support-ticket.js';
import type {
  SupportTicketAgentFilters,
  SupportTicketCountRow,
  SupportTicketRepository,
} from '../../application/ports/support-ticket-repository.js';
import {
  isSupportCategory,
  isSupportPriority,
  isSupportRoute,
  isSupportStatus,
} from '../../domain/support/support-enums.js';

export class PrismaSupportTicketRepository implements SupportTicketRepository {
  constructor(private readonly prisma: PrismaClient) {}

  async save(ticket: SupportTicket): Promise<void> {
    const s = ticket.toSnapshot();
    await this.prisma.supportTicket.upsert({
      where: { Id: s.id },
      create: {
        Id: s.id,
        TenantId: s.tenantId,
        AgentTenantId: s.agentTenantId,
        OpenedByUserId: s.openedByUserId,
        AssignedAgentId: s.assignedAgentId,
        ConversationId: s.conversationId,
        Subject: s.subject,
        Category: s.category,
        Priority: s.priority,
        Status: s.status,
        OpenedAtUtc: s.openedAtUtc,
        ClaimedAtUtc: s.claimedAtUtc,
        ResolvedAtUtc: s.resolvedAtUtc,
        ClosedAtUtc: s.closedAtUtc,
        UpdatedAtUtc: s.updatedAtUtc,
        Route: s.route ?? 'Platform',
        CustomerId: s.customerId ?? null,
      },
      update: {
        // El retiro de quien lo abrió lo pasa a otro staff (transferOwnershipBySystem).
        OpenedByUserId: s.openedByUserId,
        AssignedAgentId: s.assignedAgentId,
        Status: s.status,
        Priority: s.priority,
        ClaimedAtUtc: s.claimedAtUtc,
        ResolvedAtUtc: s.resolvedAtUtc,
        ClosedAtUtc: s.closedAtUtc,
        UpdatedAtUtc: s.updatedAtUtc,
      },
    });
  }

  async findById(id: string): Promise<SupportTicket | null> {
    const row = await this.prisma.supportTicket.findUnique({ where: { Id: id } });
    return row ? SupportTicket.rehydrate(this.toSnapshot(row)) : null;
  }

  async findByConversationId(conversationId: string): Promise<SupportTicket | null> {
    const row = await this.prisma.supportTicket.findUnique({ where: { ConversationId: conversationId } });
    return row ? SupportTicket.rehydrate(this.toSnapshot(row)) : null;
  }

  async findManyForAgentTenant(agentTenantId: string, ids: readonly string[]): Promise<SupportTicket[]> {
    if (ids.length === 0) return [];
    const rows = await this.prisma.supportTicket.findMany({
      where: { AgentTenantId: agentTenantId, Id: { in: [...ids] } },
    });
    return rows.map((row) => SupportTicket.rehydrate(this.toSnapshot(row)));
  }

  async listForCustomer(input: {
    tenantId: string;
    openedByUserId: string;
    take: number;
    skip: number;
    includeClosed?: boolean;
  }): Promise<SupportTicketSnapshot[]> {
    const whereBase = { TenantId: input.tenantId, OpenedByUserId: input.openedByUserId };
    const where = input.includeClosed
      ? whereBase
      : { ...whereBase, Status: { notIn: ['Closed'] } };
    const rows = await this.prisma.supportTicket.findMany({
      where,
      orderBy: { OpenedAtUtc: 'desc' },
      take: input.take,
      skip: input.skip,
    });
    return rows.map((r) => this.toSnapshot(r));
  }

  async countForCustomer(
    tenantId: string,
    openedByUserId: string,
    includeClosed = false,
  ): Promise<number> {
    const whereBase = { TenantId: tenantId, OpenedByUserId: openedByUserId };
    const where = includeClosed ? whereBase : { ...whereBase, Status: { notIn: ['Closed'] } };
    return this.prisma.supportTicket.count({ where });
  }

  async listForAgentTenant(input: {
    agentTenantId: string;
    assignedAgentId?: string | null;
    visibleToAgentUserId?: string | null;
    take: number;
    skip: number;
    includeClosed?: boolean;
    filters?: SupportTicketAgentFilters;
  }): Promise<SupportTicketSnapshot[]> {
    const agentScope =
      input.assignedAgentId !== undefined && input.assignedAgentId !== null
        ? { AgentTenantId: input.agentTenantId, AssignedAgentId: input.assignedAgentId }
        : { AgentTenantId: input.agentTenantId };
    const whereBase =
      input.visibleToAgentUserId && (input.assignedAgentId === null || input.assignedAgentId === undefined)
        ? {
            ...agentScope,
            OR: [
              { AssignedAgentId: input.visibleToAgentUserId },
              { AssignedAgentId: null, Status: 'Open' },
            ],
          }
        : agentScope;
    const filtered = withAgentFilters(whereBase, input.filters);
    const where = input.includeClosed
      ? filtered
      : { ...filtered, Status: { notIn: ['Closed'] } };
    const rows = await this.prisma.supportTicket.findMany({
      where,
      orderBy: { OpenedAtUtc: 'desc' },
      take: input.take,
      skip: input.skip,
    });
    return rows.map((r) => this.toSnapshot(r));
  }

  async countForAgentTenant(
    agentTenantId: string,
    assignedAgentId?: string | null,
    includeClosed = false,
    visibleToAgentUserId?: string | null,
    filters?: SupportTicketAgentFilters,
  ): Promise<number> {
    const agentScope =
      assignedAgentId !== undefined && assignedAgentId !== null
        ? { AgentTenantId: agentTenantId, AssignedAgentId: assignedAgentId }
        : { AgentTenantId: agentTenantId };
    const whereBase =
      visibleToAgentUserId && (assignedAgentId === null || assignedAgentId === undefined)
        ? {
            ...agentScope,
            OR: [
              { AssignedAgentId: visibleToAgentUserId },
              { AssignedAgentId: null, Status: 'Open' },
            ],
          }
        : agentScope;
    const filtered = withAgentFilters(whereBase, filters);
    const where = includeClosed ? filtered : { ...filtered, Status: { notIn: ['Closed'] } };
    return this.prisma.supportTicket.count({ where });
  }

  async summarizeForAgentTenant(input: {
    agentTenantId: string;
    visibleToAgentUserId?: string | null;
  }): Promise<SupportTicketCountRow[]> {
    const scope = input.visibleToAgentUserId
      ? {
          AgentTenantId: input.agentTenantId,
          OR: [{ AssignedAgentId: input.visibleToAgentUserId }, { AssignedAgentId: null, Status: 'Open' }],
        }
      : { AgentTenantId: input.agentTenantId };
    const rows = await this.prisma.supportTicket.groupBy({
      by: ['Status', 'Priority', 'AssignedAgentId'],
      where: { ...scope, Status: { notIn: ['Resolved', 'Closed'] } },
      _count: { _all: true },
    });
    return rows.map((row) => ({
      status: row.Status,
      priority: row.Priority,
      assignedAgentId: row.AssignedAgentId,
      count: row._count._all,
    }));
  }

  private toSnapshot(row: {
    Id: string;
    TenantId: string;
    AgentTenantId: string;
    OpenedByUserId: string;
    AssignedAgentId: string | null;
    ConversationId: string;
    Subject: string;
    Category: string;
    Priority: string;
    Status: string;
    OpenedAtUtc: Date;
    ClaimedAtUtc: Date | null;
    ResolvedAtUtc: Date | null;
    ClosedAtUtc: Date | null;
    UpdatedAtUtc: Date;
    Route?: string;
    CustomerId?: string | null;
  }): SupportTicketSnapshot {
    if (!isSupportCategory(row.Category)) throw new Error(`Bad category '${row.Category}'`);
    if (!isSupportPriority(row.Priority)) throw new Error(`Bad priority '${row.Priority}'`);
    if (!isSupportStatus(row.Status)) throw new Error(`Bad status '${row.Status}'`);
    return {
      id: row.Id,
      tenantId: row.TenantId,
      agentTenantId: row.AgentTenantId,
      openedByUserId: row.OpenedByUserId,
      assignedAgentId: row.AssignedAgentId,
      conversationId: row.ConversationId,
      subject: row.Subject,
      category: row.Category,
      priority: row.Priority,
      status: row.Status,
      openedAtUtc: row.OpenedAtUtc,
      claimedAtUtc: row.ClaimedAtUtc,
      resolvedAtUtc: row.ResolvedAtUtc,
      closedAtUtc: row.ClosedAtUtc,
      updatedAtUtc: row.UpdatedAtUtc,
      route: row.Route && isSupportRoute(row.Route) ? row.Route : 'Platform',
      customerId: row.CustomerId ?? null,
    };
  }
}

// Filtros de la bandeja: van en AND para no pisar el OR de visibilidad del agente.
function withAgentFilters<T extends object>(where: T, filters: SupportTicketAgentFilters | undefined): T {
  if (!filters) return where;
  const and: object[] = [];
  if (filters.tenantId) and.push({ TenantId: filters.tenantId });
  if (filters.status) and.push({ Status: filters.status });
  if (filters.priority) and.push({ Priority: filters.priority });
  if (filters.category) and.push({ Category: filters.category });
  if (filters.assignedAgentUserId) and.push({ AssignedAgentId: filters.assignedAgentUserId });
  if (filters.q) and.push({ Subject: { contains: filters.q } });
  if (filters.fromUtc) and.push({ OpenedAtUtc: { gte: filters.fromUtc } });
  if (filters.toUtc) and.push({ OpenedAtUtc: { lt: filters.toUtc } });
  if (filters.route) and.push({ Route: filters.route });
  if (filters.customerIds) and.push({ CustomerId: { in: [...filters.customerIds] } });
  return and.length === 0 ? where : { ...where, AND: and };
}
