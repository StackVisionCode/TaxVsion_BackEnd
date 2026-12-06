import { Result, makeError } from '../../domain/shared/result.js';
import type { MessageDto } from '../../contracts/socket/chat-socket-events.js';
import type { SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { ConversationRepository } from '../ports/conversation-repository.js';
import type { MessageRepository } from '../ports/message-repository.js';
import type {
  UserDirectoryEntrySnapshot,
  UserDirectoryRepository,
} from '../ports/user-directory-repository.js';
import { getMessages, type GetMessagesResult } from './get-messages.js';
import type { SupportTicket } from '../../domain/support/support-ticket.js';
import type { PlatformOperatorAudit } from '../services/platform-operator-audit.js';
import {
  PlatformOperatorActionOutcomes,
  type PlatformOperatorActionOutcome,
} from '../../contracts/events/platform-operator-events.js';

/**
 * Historial del chat de un ticket para el agente. La conversacion vive en el tenant
 * del cliente y el agente real no es participante, asi que se lee como el
 * placeholder "Support Team" y luego se hidratan nombres desde UserDirectory.
 */
export interface GetSupportAgentMessagesCommand {
  readonly ticketId: string;
  readonly agent: {
    userId: string;
    tenantId: string;
    hasAgentPermission: boolean;
    /** Tiene `platform.support.supervise`: lee tickets asignados a otro agente. */
    canSupervise: boolean;
    /** Del lado de TaxOffix (tenant de plataforma o PlatformAdmin): su lectura queda registrada. */
    isPlatformSide: boolean;
    /** IP sin recortar y traza de la petición, para el registro. */
    ip?: string | undefined;
    correlationId?: string | undefined;
  };
  readonly take: number;
  readonly beforeUtc?: string | undefined;
}

export interface GetSupportAgentMessagesDeps {
  readonly supportTickets: SupportTicketRepository;
  readonly conversations: ConversationRepository;
  readonly messages: MessageRepository;
  readonly userDirectory: UserDirectoryRepository;
  readonly operatorAudit?: Pick<PlatformOperatorAudit, 'record'> | undefined;
}

export async function getSupportAgentMessages(
  cmd: GetSupportAgentMessagesCommand,
  deps: GetSupportAgentMessagesDeps,
): Promise<Result<GetMessagesResult>> {
  const ticket = await deps.supportTickets.findById(cmd.ticketId);
  if (!ticket) {
    return Result.fail(makeError('Support.NotFound', 'Support ticket not found.'));
  }

  const canRead = ticket.canReadMessages({
    actorUserId: cmd.agent.userId,
    actorTenantId: cmd.agent.tenantId,
    actorHasAgentPermission: cmd.agent.hasAgentPermission,
    actorCanSupervise: cmd.agent.canSupervise,
  });
  // Quien abrió el ticket lee su propio chat sin registro; el lado de TaxOffix siempre deja uno.
  const audited = cmd.agent.isPlatformSide && !ticket.isOpenedBy(cmd.agent.userId, cmd.agent.tenantId);
  if (!canRead) {
    if (audited) await recordRead(cmd, ticket, deps, PlatformOperatorActionOutcomes.Denied, null);
    return Result.fail(makeError('Auth.Forbidden', 'Not allowed to read this support ticket.'));
  }

  const snap = ticket.toSnapshot();
  const result = await getMessages(
    {
      tenantId: snap.tenantId,
      conversationId: snap.conversationId,
      requesterUserId: snap.agentTenantId,
      take: cmd.take,
      ...(cmd.beforeUtc !== undefined ? { beforeUtc: cmd.beforeUtc } : {}),
    },
    deps,
  );
  if (!result.isSuccess) {
    return result;
  }

  const items = await hydrateSupportMessageSenders(result.value.items, snap, deps.userDirectory);
  if (audited) await recordRead(cmd, ticket, deps, PlatformOperatorActionOutcomes.Succeeded, items.length);
  return Result.ok({ ...result.value, items });
}

/** Lectura sensible: solo la cantidad de mensajes, nunca su contenido. */
async function recordRead(
  cmd: GetSupportAgentMessagesCommand,
  ticket: SupportTicket,
  deps: GetSupportAgentMessagesDeps,
  outcome: PlatformOperatorActionOutcome,
  messages: number | null,
): Promise<void> {
  await deps.operatorAudit?.record(
    { userId: cmd.agent.userId, ip: cmd.agent.ip, correlationId: cmd.agent.correlationId },
    {
      action: 'communication.support_messages_read',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      ...(outcome === PlatformOperatorActionOutcomes.Denied ? { outcome } : {}),
      isSensitiveRead: true,
      ...(messages !== null ? { after: { messages } } : {}),
    },
  );
}

async function hydrateSupportMessageSenders(
  messages: readonly MessageDto[],
  ticket: {
    readonly agentTenantId: string;
    readonly openedByUserId: string;
  },
  userDirectory: UserDirectoryRepository,
): Promise<readonly MessageDto[]> {
  const userIds = [
    ...new Set(
      messages
        .filter((message) => message.kind !== 'System' && message.senderId !== ticket.agentTenantId)
        .map((message) => message.senderId),
    ),
  ];
  const directory = await readUsers(userIds, userDirectory);

  return messages.map((message) => {
    if (message.senderId === ticket.agentTenantId) {
      return message.senderDisplayName === 'Support Team'
        ? message
        : { ...message, senderDisplayName: 'Support Team' };
    }

    const projected = directory.get(message.senderId);
    const displayName = projected?.displayName?.trim() || projected?.email?.trim();
    if (displayName) {
      return { ...message, senderDisplayName: displayName };
    }

    if (isGuidLike(message.senderDisplayName)) {
      return { ...message, senderDisplayName: 'Requester' };
    }

    return message;
  });
}

async function readUsers(
  userIds: readonly string[],
  userDirectory: UserDirectoryRepository,
): Promise<ReadonlyMap<string, UserDirectoryEntrySnapshot>> {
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

function isGuidLike(value: string | null | undefined): boolean {
  return (
    typeof value === 'string' &&
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value.trim())
  );
}
