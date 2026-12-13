import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../../domain/shared/result.js';
import { SupportTicket } from '../../domain/support/support-ticket.js';
import { Conversation } from '../../domain/conversations/conversation.js';
import { SupportRoute, type SupportCategory, type SupportPriority } from '../../domain/support/support-enums.js';
import type { ConversationRepository } from '../ports/conversation-repository.js';
import type { SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { PlatformTenantProvider } from '../ports/platform-tenant-provider.js';
import type { TenantSettingsProvider } from '../ports/tenant-settings-provider.js';
import type { UserPermissionsProjectionRepository } from '../ports/user-permissions-projection-repository.js';
import { SupportEventTypes, type SupportOpenedEvent } from '../../contracts/events/support-events.js';
import { CommunicationPermissions } from '../../domain/shared/permissions.js';
import type { CustomerPortalAccountRepository } from '../ports/customer-portal-account-repository.js';
import type { CustomerAssignmentProjectionRepository } from '../ports/customer-assignment-projection-repository.js';
import { officeSupportDeskUserIds } from './office-support.js';

/**
 * Abre un ticket de soporte desde el tenant customer hacia el PlatformTenant.
 * Solo la Conversation vive en el tenant customer (mensajes filtran ahi); el
 * SupportTicket es cross-tenant (customer tenant + agent tenant).
 */
export interface OpenSupportTicketCommand {
  readonly tenantId: string;
  readonly correlationId: string;
  readonly opener: { userId: string; displayName: string; actorType: string };
  readonly subject: string;
  readonly category: SupportCategory;
  readonly priority?: SupportPriority;
  readonly initialMessage?: string;
  /** CG-11: el cliente elige su oficina (por defecto) o TaxOffix; el staff siempre va a TaxOffix. */
  readonly route?: SupportRoute;
}

export interface OpenSupportTicketResult {
  readonly ticketId: string;
  readonly conversationId: string;
}

export interface OpenSupportTicketDeps {
  readonly conversations: ConversationRepository;
  readonly supportTickets: SupportTicketRepository;
  readonly publisher: IntegrationEventPublisher;
  readonly platform: PlatformTenantProvider;
  readonly settings: TenantSettingsProvider;
  readonly userPermissions: UserPermissionsProjectionRepository;
  /** El socket solo se une a sus salas al conectar: sin esto el chat del ticket nuevo no llega en vivo. */
  readonly emitter?: Pick<RealtimeEmitter, 'addUserToConversation'> | undefined;
  /** CG-11: cliente del portal y su staff asignado (pedidos a la oficina). */
  readonly customerPortalAccounts?: Pick<CustomerPortalAccountRepository, 'findActiveByUserId'> | undefined;
  readonly customerAssignments?: Pick<CustomerAssignmentProjectionRepository, 'getAssignedUserIds'> | undefined;
}

export async function openSupportTicket(
  cmd: OpenSupportTicketCommand,
  deps: OpenSupportTicketDeps,
): Promise<Result<OpenSupportTicketResult>> {
  const settings = await deps.settings.get(cmd.tenantId);
  if (!settings.chatEnabled) {
    return Result.fail(makeError('Support.Disabled', 'Communication is disabled for this tenant.'));
  }

  const isClient = cmd.opener.actorType === 'CustomerPortal';
  if (!isClient && cmd.route === SupportRoute.Office) {
    return Result.fail(
      makeError('Support.OfficeRouteForClientsOnly', 'Only clients send requests to their office.'),
    );
  }
  const route = isClient ? (cmd.route ?? SupportRoute.Office) : SupportRoute.Platform;
  const customerId = isClient ? await clientCustomerId(cmd, deps) : null;
  // Sin cliente no hay bandeja de oficina ni se sabría qué archivos no mostrar a TaxOffix.
  if (isClient && !customerId) {
    return Result.fail(makeError('Support.ClientAccountNotFound', 'Your client account is not active.'));
  }
  const agentTenantId = route === SupportRoute.Office ? cmd.tenantId : deps.platform.getPlatformTenantId();

  // Placeholder para el "agente": la Conversation Support siempre nace con dos
  // participantes — opener + un `unassigned` marker que se reemplaza al Claim.
  // Como el agente real se conoce en `claim`, dejamos al opener como Owner y
  // otro participante marker con el agentTenantId al pop del claim (via
  // `Conversation.startSupport` que ya acepta agent/customer). Aqui pasamos el
  // opener como customer y un agent placeholder = agentTenantId como userId
  // hasta que el claim reemplace su identidad.
  const ticketId = randomUUID();
  const conversationResult = Conversation.startSupport({
    tenantId: cmd.tenantId,
    ticketId,
    agent:
      route === SupportRoute.Office
        ? { userId: agentTenantId, displayName: 'Office team', actorType: 'TenantAdmin' }
        : { userId: agentTenantId, displayName: 'Support Team', actorType: 'PlatformAdmin' },
    customer: cmd.opener,
  });
  if (!conversationResult.isSuccess) return Result.fail(conversationResult.error);

  const ticketResult = SupportTicket.open({
    // El ticket se guarda con el id que ya lleva su conversación.
    id: ticketId,
    tenantId: cmd.tenantId,
    agentTenantId,
    openedByUserId: cmd.opener.userId,
    conversationId: conversationResult.value.id,
    subject: cmd.subject,
    category: cmd.category,
    ...(cmd.priority !== undefined ? { priority: cmd.priority } : {}),
    route,
    customerId,
  });
  if (!ticketResult.isSuccess) return Result.fail(ticketResult.error);
  const ticket = ticketResult.value;

  const conversation = conversationResult.value;
  if (cmd.initialMessage && cmd.initialMessage.trim().length > 0) {
    const initial = conversation.sendText({ senderId: cmd.opener.userId, body: cmd.initialMessage });
    if (!initial.isSuccess) return Result.fail(initial.error);
  }

  await deps.conversations.save(conversation);
  await deps.supportTickets.save(ticket);

  const snapshot = ticket.toSnapshot();
  // Oficina: el staff que ve a ese cliente; TaxOffix: sus agentes.
  const supportRecipients =
    route === SupportRoute.Office && customerId
      ? (await officeSupportDeskUserIds(cmd.tenantId, customerId, deps)).map((userId) => ({ userId }))
      : await deps.userPermissions.findActiveSupportRecipients(agentTenantId, CommunicationPermissions.SupportAgent);
  const event: SupportOpenedEvent = {
    eventId: randomUUID(),
    eventType: SupportEventTypes.Opened,
    tenantId: cmd.tenantId,
    correlationId: cmd.correlationId,
    occurredOnUtc: snapshot.openedAtUtc.toISOString(),
    ticketId: snapshot.id,
    agentTenantId: snapshot.agentTenantId,
    supportRecipientUserIds: supportRecipients.map((recipient) => recipient.userId),
    openedByUserId: snapshot.openedByUserId,
    conversationId: snapshot.conversationId,
    subject: snapshot.subject,
    category: snapshot.category,
    priority: snapshot.priority,
  };
  await deps.publisher.enqueue(event);
  deps.emitter?.addUserToConversation?.({
    tenantId: snapshot.tenantId,
    userId: snapshot.openedByUserId,
    conversationId: snapshot.conversationId,
  });

  return Result.ok({ ticketId: snapshot.id, conversationId: snapshot.conversationId });
}

/** Cliente activo del portal en esta oficina, o null. */
async function clientCustomerId(cmd: OpenSupportTicketCommand, deps: OpenSupportTicketDeps): Promise<string | null> {
  const account = await deps.customerPortalAccounts?.findActiveByUserId(cmd.opener.userId);
  if (!account || !account.isActive || account.tenantId.toLowerCase() !== cmd.tenantId.toLowerCase()) return null;
  return account.customerId;
}
