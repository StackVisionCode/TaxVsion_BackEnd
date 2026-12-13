import { Result } from '../../domain/shared/result.js';
import type { SupportTicketAgentFilters, SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { ConversationActivity, ConversationActivityReader } from '../ports/conversation-activity-reader.js';
import type {
  UserDirectoryEntrySnapshot,
  UserDirectoryRepository,
} from '../ports/user-directory-repository.js';

export interface SupportTicketDto {
  id: string;
  tenantId: string;
  agentTenantId: string;
  openedByUserId: string;
  requesterDisplayName: string | null;
  requesterEmail: string | null;
  requesterActorType: string | null;
  assignedAgentId: string | null;
  assignedAgentDisplayName: string | null;
  assignedAgentEmail: string | null;
  conversationId: string;
  subject: string;
  category: 'Billing' | 'Technical' | 'Account' | 'Other';
  priority: 'Low' | 'Normal' | 'High' | 'Urgent';
  status: 'Open' | 'Claimed' | 'WaitingCustomer' | 'WaitingAgent' | 'Resolved' | 'Closed';
  openedAtUtc: string;
  claimedAtUtc: string | null;
  resolvedAtUtc: string | null;
  closedAtUtc: string | null;
  updatedAtUtc: string;
  /** CG-11: Office = bandeja de la oficina; Platform = TaxOffix. */
  route: 'Office' | 'Platform';
  /** Bandeja del que abrió el ticket: mensajes de soporte sin leer y el último mensaje (solo en su lista). */
  unreadCount?: number;
  lastMessage?: SupportTicketLastMessageDto | null;
}

export interface SupportTicketLastMessageDto {
  fromMe: boolean;
  kind: string;
  /** Texto recortado; null si se borró o no es texto. */
  preview: string | null;
  isDeleted: boolean;
  createdAtUtc: string;
}

export interface ListForCustomerQuery {
  readonly tenantId: string;
  readonly openedByUserId: string;
  readonly page: number;
  readonly size: number;
  readonly includeClosed?: boolean;
}

export interface ListForAgentQuery {
  readonly agentTenantId: string;
  readonly actorUserId?: string | null;
  /** Ve toda la bandeja (supervisor); si no, solo sus tickets y la cola sin asignar. */
  readonly isPlatformAdmin?: boolean;
  readonly assignedAgentId?: string | null;
  readonly page: number;
  readonly size: number;
  readonly includeClosed?: boolean;
  readonly filters?: SupportTicketAgentFilters;
}

export interface GetSupportTicketQuery {
  readonly ticketId: string;
  readonly actor: {
    readonly userId: string;
    readonly tenantId: string;
    readonly hasAgentPermission: boolean;
    readonly isPlatformAdmin: boolean;
  };
}

export interface ListResult {
  readonly items: readonly SupportTicketDto[];
  readonly page: number;
  readonly size: number;
  readonly totalCount: number;
}

function toDto(snap: {
  id: string;
  tenantId: string;
  agentTenantId: string;
  openedByUserId: string;
  assignedAgentId: string | null;
  conversationId: string;
  subject: string;
  category: string;
  priority: string;
  status: string;
  openedAtUtc: Date;
  claimedAtUtc: Date | null;
  resolvedAtUtc: Date | null;
  closedAtUtc: Date | null;
  updatedAtUtc: Date;
  route?: 'Office' | 'Platform';
}, users: ReadonlyMap<string, UserDirectoryEntrySnapshot>): SupportTicketDto {
  const requester = users.get(snap.openedByUserId) ?? null;
  const assignedAgent = snap.assignedAgentId ? users.get(snap.assignedAgentId) ?? null : null;
  return {
    id: snap.id,
    tenantId: snap.tenantId,
    agentTenantId: snap.agentTenantId,
    openedByUserId: snap.openedByUserId,
    requesterDisplayName: requester?.displayName ?? null,
    requesterEmail: requester?.email ?? null,
    requesterActorType: requester?.actorType ?? null,
    assignedAgentId: snap.assignedAgentId,
    assignedAgentDisplayName: assignedAgent?.displayName ?? null,
    assignedAgentEmail: assignedAgent?.email ?? null,
    conversationId: snap.conversationId,
    subject: snap.subject,
    category: snap.category as SupportTicketDto['category'],
    priority: snap.priority as SupportTicketDto['priority'],
    status: snap.status as SupportTicketDto['status'],
    openedAtUtc: snap.openedAtUtc.toISOString(),
    claimedAtUtc: snap.claimedAtUtc ? snap.claimedAtUtc.toISOString() : null,
    resolvedAtUtc: snap.resolvedAtUtc ? snap.resolvedAtUtc.toISOString() : null,
    closedAtUtc: snap.closedAtUtc ? snap.closedAtUtc.toISOString() : null,
    updatedAtUtc: snap.updatedAtUtc.toISOString(),
    route: snap.route ?? 'Platform',
  };
}

export async function listSupportTicketsForCustomer(
  q: ListForCustomerQuery,
  deps: {
    supportTickets: SupportTicketRepository;
    userDirectory: UserDirectoryRepository;
    conversationActivity?: ConversationActivityReader;
  },
): Promise<Result<ListResult>> {
  const size = Math.min(Math.max(q.size, 1), 100);
  const page = Math.max(q.page, 1);
  const [items, totalCount] = await Promise.all([
    deps.supportTickets.listForCustomer({
      tenantId: q.tenantId,
      openedByUserId: q.openedByUserId,
      take: size,
      skip: (page - 1) * size,
      ...(q.includeClosed !== undefined ? { includeClosed: q.includeClosed } : {}),
    }),
    deps.supportTickets.countForCustomer(q.tenantId, q.openedByUserId, q.includeClosed ?? false),
  ]);
  const [users, activity] = await Promise.all([
    readTicketUsers(items, deps.userDirectory),
    deps.conversationActivity
      ? deps.conversationActivity.readForUser({
          tenantId: q.tenantId,
          userId: q.openedByUserId,
          conversationIds: items.map((item) => item.conversationId),
        })
      : Promise.resolve(new Map<string, ConversationActivity>()),
  ]);
  return Result.ok({
    items: items.map((item) => withActivity(toDto(item, users), activity.get(item.conversationId), q.openedByUserId)),
    page,
    size,
    totalCount,
  });
}

function withActivity(dto: SupportTicketDto, activity: ConversationActivity | undefined, viewerId: string): SupportTicketDto {
  const last = activity?.lastMessage ?? null;
  return {
    ...dto,
    unreadCount: activity?.unreadCount ?? 0,
    lastMessage: last
      ? {
          fromMe: last.senderId === viewerId.toLowerCase(),
          kind: last.kind,
          preview: last.isDeleted ? null : last.body,
          isDeleted: last.isDeleted,
          createdAtUtc: last.createdAtUtc.toISOString(),
        }
      : null,
  };
}

export async function listSupportTicketsForAgent(
  q: ListForAgentQuery,
  deps: { supportTickets: SupportTicketRepository; userDirectory: UserDirectoryRepository },
): Promise<Result<ListResult>> {
  const size = Math.min(Math.max(q.size, 1), 100);
  const page = Math.max(q.page, 1);
  const visibleToAgentUserId =
    q.assignedAgentId === undefined && q.isPlatformAdmin !== true ? q.actorUserId ?? null : null;
  const [items, totalCount] = await Promise.all([
    deps.supportTickets.listForAgentTenant({
      agentTenantId: q.agentTenantId,
      assignedAgentId: q.assignedAgentId ?? null,
      visibleToAgentUserId,
      take: size,
      skip: (page - 1) * size,
      ...(q.includeClosed !== undefined ? { includeClosed: q.includeClosed } : {}),
      ...(q.filters ? { filters: q.filters } : {}),
    }),
    deps.supportTickets.countForAgentTenant(
      q.agentTenantId,
      q.assignedAgentId ?? null,
      q.includeClosed ?? false,
      visibleToAgentUserId,
      q.filters,
    ),
  ]);
  const users = await readTicketUsers(items, deps.userDirectory);
  return Result.ok({ items: items.map((item) => toDto(item, users)), page, size, totalCount });
}

/**
 * CG-11: bandeja de soporte de la oficina (pedidos de sus clientes). `customerIds` null = todos los clientes;
 * con lista, solo los de esos clientes. Lleva el último mensaje y los no leídos de quien mira.
 */
export async function listSupportTicketsForOfficeDesk(
  q: {
    readonly tenantId: string;
    readonly viewerUserId: string;
    readonly customerIds: readonly string[] | null;
    readonly page: number;
    readonly size: number;
    readonly includeClosed?: boolean;
  },
  deps: {
    supportTickets: Pick<SupportTicketRepository, 'listForAgentTenant' | 'countForAgentTenant'>;
    userDirectory: UserDirectoryRepository;
    conversationActivity?: ConversationActivityReader;
  },
): Promise<Result<ListResult>> {
  const size = Math.min(Math.max(q.size, 1), 100);
  const page = Math.max(q.page, 1);
  if (q.customerIds !== null && q.customerIds.length === 0) return Result.ok({ items: [], page, size, totalCount: 0 });
  const filters: SupportTicketAgentFilters = {
    route: 'Office',
    ...(q.customerIds !== null ? { customerIds: q.customerIds } : {}),
  };
  const [items, totalCount] = await Promise.all([
    deps.supportTickets.listForAgentTenant({
      agentTenantId: q.tenantId,
      take: size,
      skip: (page - 1) * size,
      ...(q.includeClosed !== undefined ? { includeClosed: q.includeClosed } : {}),
      filters,
    }),
    deps.supportTickets.countForAgentTenant(q.tenantId, null, q.includeClosed ?? false, null, filters),
  ]);
  const [users, activity] = await Promise.all([
    readTicketUsers(items, deps.userDirectory),
    deps.conversationActivity
      ? deps.conversationActivity.readForUser({
          tenantId: q.tenantId,
          userId: q.viewerUserId,
          conversationIds: items.map((item) => item.conversationId),
        })
      : Promise.resolve(new Map<string, ConversationActivity>()),
  ]);
  return Result.ok({
    items: items.map((item) => withActivity(toDto(item, users), activity.get(item.conversationId), q.viewerUserId)),
    page,
    size,
    totalCount,
  });
}

export interface SupportTicketCounts {
  /** Tickets vivos (sin Resolved ni Closed) que el actor puede ver. */
  readonly open: number;
  readonly unassigned: number;
  readonly urgent: number;
  readonly mine: number;
}

/** Conteos de la bandeja para el Overview de la consola. El agente sin supervisión cuenta solo lo que ve. */
export async function countSupportTicketsForAgent(
  q: { readonly agentTenantId: string; readonly actorUserId: string; readonly canSupervise: boolean },
  deps: { supportTickets: SupportTicketRepository },
): Promise<SupportTicketCounts> {
  const rows = await deps.supportTickets.summarizeForAgentTenant({
    agentTenantId: q.agentTenantId,
    visibleToAgentUserId: q.canSupervise ? null : q.actorUserId,
  });
  const actor = q.actorUserId.toLowerCase();
  const counts = { open: 0, unassigned: 0, urgent: 0, mine: 0 };
  for (const row of rows) {
    counts.open += row.count;
    if (row.assignedAgentId === null) counts.unassigned += row.count;
    if (row.priority === 'Urgent') counts.urgent += row.count;
    if (row.assignedAgentId?.toLowerCase() === actor) counts.mine += row.count;
  }
  return counts;
}

export async function getSupportTicket(
  q: GetSupportTicketQuery,
  deps: { supportTickets: SupportTicketRepository; userDirectory: UserDirectoryRepository },
): Promise<Result<SupportTicketDto>> {
  const ticket = await deps.supportTickets.findById(q.ticketId);
  if (!ticket) {
    return Result.fail({ code: 'Support.NotFound', message: 'Ticket not found.' });
  }

  const canAccess = ticket.canBeAccessedBy({
    actorUserId: q.actor.userId,
    actorTenantId: q.actor.tenantId,
    actorHasAgentPermission: q.actor.hasAgentPermission,
    isPlatformAdmin: q.actor.isPlatformAdmin,
  });
  if (!canAccess) {
    return Result.fail({ code: 'Auth.Forbidden', message: 'Not authorized on this ticket.' });
  }

  const snapshot = ticket.toSnapshot();
  const users = await readTicketUsers([snapshot], deps.userDirectory);
  return Result.ok(toDto(snapshot, users));
}

async function readTicketUsers(
  tickets: readonly {
    openedByUserId: string;
    assignedAgentId: string | null;
  }[],
  userDirectory: UserDirectoryRepository,
): Promise<ReadonlyMap<string, UserDirectoryEntrySnapshot>> {
  const userIds = [
    ...new Set(
      tickets.flatMap((ticket) =>
        ticket.assignedAgentId ? [ticket.openedByUserId, ticket.assignedAgentId] : [ticket.openedByUserId],
      ),
    ),
  ];

  if (userIds.length === 0) {
    return new Map();
  }

  const entries = userDirectory.findByUserIds
    ? await userDirectory.findByUserIds(userIds)
    : await Promise.all(userIds.map((userId) => userDirectory.findByUserId(userId))).then((items) =>
        items.filter((item): item is UserDirectoryEntrySnapshot => item !== null),
      );

  return new Map(entries.map((entry) => [entry.userId, entry]));
}
