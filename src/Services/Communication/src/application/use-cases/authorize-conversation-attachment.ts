import { Result, makeError } from '../../domain/shared/result.js';
import type { ConversationRepository } from '../ports/conversation-repository.js';
import type { MessageRepository } from '../ports/message-repository.js';
import type {
  AttachmentTrackingRepository,
  AttachmentTrackingSnapshot,
} from '../ports/attachment-tracking-repository.js';
import { SYSTEM_SENDER_ID } from '../../domain/conversations/message.js';
import { portalSeesRecordings, type PortalRecordingAccessDeps } from '../services/recording-visibility.js';
import { canOfficeReadClosedClientChat, type ClosedClientChatAccessDeps } from './closed-client-chat-access.js';

/**
 * Decision unica de acceso a un adjunto de chat: el archivo existe, pertenece a
 * la conversacion indicada y el caller es participante activo de ella.
 *
 * Communication es la autoridad de membresia — CloudStorage solo sabe de duenos
 * (`ownerType`), y un adjunto de chat es `ownerType=Communication`, invisible al
 * scope por-dueno de un CustomerPortal. Aca esta la unica frontera de acceso; la
 * emision del presigned se delega a CloudStorage como actor `Service`.
 *
 * Devuelve el tracking (con su Status de escaneo) para que cada caller aplique su
 * propia politica sobre el estado (metadata lo muestra tal cual; download-url exige
 * `Available`). Reutilizable para cualquier blob de Communication accedido por
 * participantes (recordings/transcripts/support), no solo adjuntos de chat.
 */
export interface AuthorizeConversationAttachmentCommand {
  readonly tenantId: string;
  readonly userId: string;
  readonly conversationId: string;
  readonly fileId: string;
  /** D-4: con el tipo de actor, el staff con permiso sobre el cliente abre adjuntos de su chat cerrado por un retiro. */
  readonly actorType?: string;
}

export interface AuthorizeConversationAttachmentDeps extends ClosedClientChatAccessDeps {
  readonly effectiveSettings?: PortalRecordingAccessDeps['effectiveSettings'];
  readonly conversations: ConversationRepository;
  readonly attachmentTracking: AttachmentTrackingRepository;
  /** F8b (D-21): para el corte por ingreso del cliente en grupos. */
  readonly messages?: Pick<MessageRepository, 'findById' | 'findForwardWithAttachment'> | undefined;
}

export async function authorizeConversationAttachment(
  command: AuthorizeConversationAttachmentCommand,
  deps: AuthorizeConversationAttachmentDeps,
): Promise<Result<AttachmentTrackingSnapshot>> {
  const tracking = await deps.attachmentTracking.findByFileId(command.fileId);
  // Respuesta uniforme (NotFound) para archivo inexistente, de otro tenant o de
  // otra conversacion: nunca revelamos la existencia de un adjunto que el caller
  // no tiene derecho a ver (anti-enumeracion).
  if (!tracking || tracking.tenantId !== command.tenantId) {
    return Result.fail(makeError('Chat.Attachment.NotFound', 'Attachment not found.'));
  }
  // El archivo queda ligado a su chat original: en otro chat solo vale si hay un reenvío vivo.
  const forward =
    tracking.conversationId === command.conversationId
      ? null
      : await deps.messages?.findForwardWithAttachment?.(command.tenantId, command.conversationId, command.fileId);
  if (tracking.conversationId !== command.conversationId && !forward) {
    return Result.fail(makeError('Chat.Attachment.NotFound', 'Attachment not found.'));
  }

  const conversation = await deps.conversations.findById(command.tenantId, command.conversationId, 0);
  if (!conversation) {
    return Result.fail(makeError('Chat.Attachment.NotFound', 'Attachment not found.'));
  }
  if (
    !conversation.isParticipant(command.userId) &&
    !(await canOfficeReadClosedClientChat(conversation, { userId: command.userId, actorType: command.actorType }, deps))
  ) {
    return Result.fail(makeError('Chat.Conversation.NotParticipant', 'User is not a participant.'));
  }
  // El adjunto de un mensaje de sistema es el transcript de una llamada: sigue la regla de las grabaciones.
  if (command.actorType === 'CustomerPortal') {
    const message = await deps.messages?.findById(command.tenantId, tracking.messageId);
    const viewer = { tenantId: command.tenantId, userId: command.userId, actorType: command.actorType };
    if (message?.toSnapshot().senderId === SYSTEM_SENDER_ID && !(await portalSeesRecordings(viewer, deps))) {
      return Result.fail(makeError('Chat.Attachment.NotFound', 'Attachment not found.'));
    }
  }
  // F8b (D-21): un adjunto anterior al ingreso del cliente no existe para él (misma respuesta uniforme).
  const floor = conversation.historyVisibleFrom(command.userId);
  if (floor && deps.messages) {
    const message = forward ?? (await deps.messages.findById(command.tenantId, tracking.messageId));
    if (!message || message.toSnapshot().createdAtUtc < floor) {
      return Result.fail(makeError('Chat.Attachment.NotFound', 'Attachment not found.'));
    }
  }

  return Result.ok(tracking);
}
