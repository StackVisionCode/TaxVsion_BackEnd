import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../../domain/shared/result.js';
import { SupportRoute } from '../../domain/support/support-enums.js';
import type { SupportTicket } from '../../domain/support/support-ticket.js';
import { SupportEventTypes, type SupportClaimedEvent } from '../../contracts/events/support-events.js';
import type { ConversationActivityReader } from '../ports/conversation-activity-reader.js';
import type { ConversationRepository } from '../ports/conversation-repository.js';
import type { CustomerAssignmentProjectionRepository } from '../ports/customer-assignment-projection-repository.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { UserDirectoryRepository } from '../ports/user-directory-repository.js';
import type { UserPermissionsProjectionRepository } from '../ports/user-permissions-projection-repository.js';
import { CUSTOMERS_VIEW_ALL, seesAllCustomers } from './customer-visibility.js';
import { listSupportTicketsForOfficeDesk, type ListResult } from './support-queries.js';

/**
 * CG-11 (D-96): bandeja de soporte de la oficina. Lo que un cliente del portal manda a "My office" lo atiende el
 * staff que ve a ese cliente: quien tiene `customers.view_all` (el administrador) o está asignado a él.
 */
const OFFICE_STAFF = new Set(['TenantEmployee', 'TenantAdmin']);

export interface OfficeStaff {
  readonly userId: string;
  readonly tenantId: string;
  readonly actorType: string;
}

export interface OfficeDeskDeps {
  readonly userPermissions: Pick<UserPermissionsProjectionRepository, 'findByUserId'>;
  readonly customerAssignments: Pick<CustomerAssignmentProjectionRepository, 'isAssigned'>;
}

/** Staff que recibe el aviso de un pedido nuevo de ese cliente. */
export async function officeSupportDeskUserIds(
  tenantId: string,
  customerId: string,
  deps: {
    readonly userPermissions: Pick<UserPermissionsProjectionRepository, 'findActiveSupportRecipients'>;
    readonly customerAssignments?: Pick<CustomerAssignmentProjectionRepository, 'getAssignedUserIds'> | undefined;
  },
): Promise<string[]> {
  const [admins, assigned] = await Promise.all([
    deps.userPermissions.findActiveSupportRecipients(tenantId, CUSTOMERS_VIEW_ALL),
    deps.customerAssignments?.getAssignedUserIds(tenantId, customerId) ?? Promise.resolve([]),
  ]);
  const ids = new Map<string, string>();
  for (const id of [...admins.map((a) => a.userId), ...assigned]) ids.set(id.toLowerCase(), id);
  return [...ids.values()];
}

/** El staff atiende este pedido: es de su oficina y ve al cliente. */
export async function isOfficeSupportDesk(
  ticket: SupportTicket,
  staff: OfficeStaff,
  deps: OfficeDeskDeps,
): Promise<boolean> {
  if (ticket.route !== SupportRoute.Office || !ticket.customerId) return false;
  if (!OFFICE_STAFF.has(staff.actorType)) return false;
  if (staff.tenantId.toLowerCase() !== ticket.tenantId.toLowerCase()) return false;
  return (
    (await seesAllCustomers(staff, deps.userPermissions as UserPermissionsProjectionRepository)) ||
    (await deps.customerAssignments.isAssigned(ticket.tenantId, ticket.customerId, staff.userId))
  );
}

/** Bandeja de la oficina: todos los pedidos (view_all) o solo los de sus clientes asignados. */
export async function listOfficeSupportTickets(
  q: {
    readonly tenantId: string;
    readonly staff: OfficeStaff;
    readonly page: number;
    readonly size: number;
    readonly includeClosed?: boolean;
  },
  deps: OfficeDeskDeps & {
    readonly customerAssignments: Pick<CustomerAssignmentProjectionRepository, 'getAssignedCustomerIds'>;
    readonly supportTickets: Pick<SupportTicketRepository, 'listForAgentTenant' | 'countForAgentTenant'>;
    readonly userDirectory: UserDirectoryRepository;
    readonly conversationActivity?: ConversationActivityReader;
  },
): Promise<Result<ListResult>> {
  if (!OFFICE_STAFF.has(q.staff.actorType)) {
    return Result.fail(makeError('Auth.Forbidden', 'Only office staff see the office support inbox.'));
  }
  const seesAll = await seesAllCustomers(q.staff, deps.userPermissions as UserPermissionsProjectionRepository);
  const customerIds = seesAll ? null : await deps.customerAssignments.getAssignedCustomerIds(q.tenantId, q.staff.userId);
  return listSupportTicketsForOfficeDesk(
    {
      tenantId: q.tenantId,
      viewerUserId: q.staff.userId,
      customerIds,
      page: q.page,
      size: q.size,
      ...(q.includeClosed !== undefined ? { includeClosed: q.includeClosed } : {}),
    },
    deps,
  );
}

export interface ClaimOfficeSupportTicketCommand {
  readonly ticketId: string;
  readonly correlationId: string;
  readonly staff: OfficeStaff & { readonly displayName: string };
}

/** Tomar el pedido: queda asignado y quien lo toma entra al chat del ticket como miembro. */
export async function claimOfficeSupportTicket(
  cmd: ClaimOfficeSupportTicketCommand,
  deps: OfficeDeskDeps & {
    readonly supportTickets: Pick<SupportTicketRepository, 'findById' | 'save'>;
    readonly conversations: Pick<ConversationRepository, 'findById' | 'save'>;
    readonly publisher: IntegrationEventPublisher;
    readonly emitter?: Pick<RealtimeEmitter, 'addUserToConversation'> | undefined;
  },
): Promise<Result<{ ticketId: string; assignedAgentId: string; conversationId: string }>> {
  const ticket = await deps.supportTickets.findById(cmd.ticketId);
  if (!ticket) return Result.fail(makeError('Support.NotFound', 'Ticket not found.'));
  if (!(await isOfficeSupportDesk(ticket, cmd.staff, deps))) {
    return Result.fail(makeError('Auth.Forbidden', 'You do not handle requests from this client.'));
  }
  const conversation = await deps.conversations.findById(ticket.tenantId, ticket.conversationId, 0);
  if (!conversation) return Result.fail(makeError('Chat.Conversation.NotFound', 'Conversation not found.'));

  const claimed = ticket.claim({ agentUserId: cmd.staff.userId });
  if (!claimed.isSuccess) return Result.fail(claimed.error);
  const joined = conversation.joinSupportResponder({
    member: { userId: cmd.staff.userId, displayName: cmd.staff.displayName, actorType: cmd.staff.actorType },
  });
  if (!joined.isSuccess) return Result.fail(joined.error);

  await deps.conversations.save(conversation);
  await deps.supportTickets.save(ticket);

  const now = new Date().toISOString();
  const event: SupportClaimedEvent = {
    eventId: randomUUID(),
    eventType: SupportEventTypes.Claimed,
    tenantId: ticket.tenantId,
    correlationId: cmd.correlationId,
    occurredOnUtc: now,
    ticketId: ticket.id,
    assignedAgentId: cmd.staff.userId,
    claimedAtUtc: now,
    openedByUserId: ticket.openedByUserId,
    agentTenantId: ticket.agentTenantId,
    conversationId: ticket.conversationId,
  };
  await deps.publisher.enqueue(event);
  // El socket solo se une a sus salas al conectar: sin esto el chat no llega en vivo a quien lo tomó.
  deps.emitter?.addUserToConversation?.({
    tenantId: ticket.tenantId,
    userId: cmd.staff.userId,
    conversationId: ticket.conversationId,
  });
  return Result.ok({ ticketId: ticket.id, assignedAgentId: cmd.staff.userId, conversationId: ticket.conversationId });
}
