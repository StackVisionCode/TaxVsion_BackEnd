import { Result, makeError } from '../../domain/shared/result.js';
import type { SupportTicket } from '../../domain/support/support-ticket.js';
import type { SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { PlatformOperatorAudit } from '../services/platform-operator-audit.js';
import {
  PlatformOperatorActionOutcomes,
  type PlatformOperatorActionOutcome,
} from '../../contracts/events/platform-operator-events.js';

/** Acciones del registro del operador para las lecturas del soporte. */
export const SupportReadActions = {
  ChatJoined: 'communication.support_chat_joined',
  TicketRead: 'communication.support_ticket_read',
  TicketsListed: 'communication.support_tickets_listed',
  AttachmentViewed: 'communication.support_attachment_viewed',
  AttachmentOpened: 'communication.support_attachment_opened',
} as const;

/**
 * Quien atiende un ticket desde la consola o la app de soporte. Agente: sus tickets y la cola sin asignar;
 * supervisor (`platform.support.supervise`): todos. Toda lectura del lado de TaxOffix queda registrada.
 */
export interface SupportDeskActor {
  readonly userId: string;
  readonly tenantId: string;
  readonly hasAgentPermission: boolean;
  readonly canSupervise: boolean;
  /** Tenant de plataforma o PlatformAdmin: su lectura deja registro del operador. */
  readonly isPlatformSide: boolean;
  readonly ip?: string | undefined;
  readonly correlationId?: string | undefined;
}

export interface SupportDeskAuditDeps {
  readonly operatorAudit?: Pick<PlatformOperatorAudit, 'record'> | undefined;
}

/** Puede leer el chat del ticket (y sus adjuntos). */
export function canReadSupportChat(ticket: SupportTicket, actor: SupportDeskActor): boolean {
  return ticket.canReadMessages({
    actorUserId: actor.userId,
    actorTenantId: actor.tenantId,
    actorHasAgentPermission: actor.hasAgentPermission,
    actorCanSupervise: actor.canSupervise,
  });
}

/** Puede escribir como «Support Team»: el agente asignado o un supervisor, con el ticket sin cerrar. */
export function canWriteSupportChat(ticket: SupportTicket, actor: SupportDeskActor): boolean {
  const snap = ticket.toSnapshot();
  const isAssigned = actor.userId === snap.assignedAgentId && actor.tenantId === snap.agentTenantId;
  return isAssigned || actor.canSupervise;
}

/** Lectura sensible del lado de TaxOffix: sin textos ni nombres, solo ids. */
export async function recordSupportRead(
  deps: SupportDeskAuditDeps,
  actor: SupportDeskActor,
  ticket: SupportTicket,
  action: string,
  outcome: PlatformOperatorActionOutcome,
  after?: object,
): Promise<void> {
  if (!actor.isPlatformSide || ticket.isOpenedBy(actor.userId, actor.tenantId)) return;
  await deps.operatorAudit?.record(
    { userId: actor.userId, ip: actor.ip, correlationId: actor.correlationId },
    {
      action,
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      ...(outcome === PlatformOperatorActionOutcomes.Denied ? { outcome } : {}),
      isSensitiveRead: true,
      ...(after && outcome !== PlatformOperatorActionOutcomes.Denied ? { after } : {}),
    },
  );
}

export interface AuthorizeSupportChatJoinCommand {
  readonly ticketId: string;
  readonly actor: SupportDeskActor;
}

export interface AuthorizeSupportChatJoinDeps extends SupportDeskAuditDeps {
  readonly supportTickets: Pick<SupportTicketRepository, 'findById'>;
}

/** Unirse al chat en vivo de un ticket (`support.agent.join`): misma regla que leer sus mensajes. */
export async function authorizeSupportChatJoin(
  cmd: AuthorizeSupportChatJoinCommand,
  deps: AuthorizeSupportChatJoinDeps,
): Promise<Result<{ readonly room: string }>> {
  const ticket = await deps.supportTickets.findById(cmd.ticketId);
  if (!ticket) return Result.fail(makeError('Support.NotFound', 'Support ticket not found.'));

  if (!canReadSupportChat(ticket, cmd.actor)) {
    await recordSupportRead(deps, cmd.actor, ticket, SupportReadActions.ChatJoined, PlatformOperatorActionOutcomes.Denied);
    return Result.fail(makeError('Auth.Forbidden', 'Not allowed to read this support ticket.'));
  }
  await recordSupportRead(deps, cmd.actor, ticket, SupportReadActions.ChatJoined, PlatformOperatorActionOutcomes.Succeeded);
  const snap = ticket.toSnapshot();
  // La conversación vive en el tenant del cliente.
  return Result.ok({ room: `t:${snap.tenantId}:c:${snap.conversationId}` });
}
