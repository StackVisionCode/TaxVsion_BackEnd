import { Result, makeError } from '../../domain/shared/result.js';
import { SupportStatus } from '../../domain/support/support-enums.js';
import type { SupportTicket } from '../../domain/support/support-ticket.js';
import type { SupportTicketRepository } from '../ports/support-ticket-repository.js';
import type { CloudStorageInitiatedUpload } from '../ports/cloudstorage-upload-client.js';
import { PlatformOperatorActionOutcomes } from '../../contracts/events/platform-operator-events.js';
import {
  getAttachmentDownloadUrl,
  type AttachmentDownloadUrlResult,
  type GetAttachmentDownloadUrlDeps,
} from './get-attachment-download-url.js';
import {
  getAttachmentMetadata,
  type AttachmentMetadataResult,
  type GetAttachmentMetadataDeps,
} from './get-attachment-metadata.js';
import { createAttachmentUpload, type CreateAttachmentUploadDeps } from './create-attachment-upload.js';
import {
  completeAttachmentUpload,
  type CompleteAttachmentUploadDeps,
  type CompleteAttachmentUploadResult,
} from './complete-attachment-upload.js';
import {
  canReadSupportChat,
  canWriteSupportChat,
  recordSupportRead,
  SupportReadActions,
  type SupportDeskActor,
  type SupportDeskAuditDeps,
} from './support-chat-access.js';

/**
 * Adjuntos del chat de un ticket para el lado de soporte. La conversación vive en la oficina del cliente y el
 * agente no es participante: se autoriza por el ticket y se lee o sube como el marcador «Support Team». La URL
 * la firma CloudStorage con su vida corta (`SignedUrlMinutes`); cada lectura del lado de TaxOffix queda registrada.
 */
export interface SupportAttachmentCommand {
  readonly ticketId: string;
  readonly fileId: string;
  readonly actor: SupportDeskActor;
}

interface TicketDeps extends SupportDeskAuditDeps {
  readonly supportTickets: Pick<SupportTicketRepository, 'findById'>;
}

export async function getSupportAttachmentDownloadUrl(
  cmd: SupportAttachmentCommand,
  deps: GetAttachmentDownloadUrlDeps & TicketDeps,
): Promise<Result<AttachmentDownloadUrlResult>> {
  return readAttachment(cmd, deps, SupportReadActions.AttachmentOpened, (reader) =>
    getAttachmentDownloadUrl(reader, deps),
  );
}

export async function getSupportAttachmentMetadata(
  cmd: SupportAttachmentCommand,
  deps: GetAttachmentMetadataDeps & TicketDeps,
): Promise<Result<AttachmentMetadataResult>> {
  return readAttachment(cmd, deps, SupportReadActions.AttachmentViewed, (reader) => getAttachmentMetadata(reader, deps));
}

export interface CreateSupportAttachmentUploadCommand {
  readonly ticketId: string;
  readonly actor: SupportDeskActor;
  readonly originalName: string;
  readonly contentType: string;
  readonly sizeBytes: number;
}

/** El agente asignado (o un supervisor) sube como «Support Team»; luego envía con `support.agent.send_message`. */
export async function createSupportAttachmentUpload(
  cmd: CreateSupportAttachmentUploadCommand,
  deps: CreateAttachmentUploadDeps & TicketDeps,
): Promise<Result<CloudStorageInitiatedUpload>> {
  const ticket = await writableTicket(cmd.ticketId, cmd.actor, deps);
  if (!ticket.isSuccess) return Result.fail(ticket.error);
  const snap = ticket.value.toSnapshot();
  return createAttachmentUpload(
    {
      tenantId: snap.tenantId,
      userId: snap.agentTenantId,
      conversationId: snap.conversationId,
      originalName: cmd.originalName,
      contentType: cmd.contentType,
      sizeBytes: cmd.sizeBytes,
    },
    deps,
  );
}

export async function completeSupportAttachmentUpload(
  cmd: SupportAttachmentCommand,
  deps: CompleteAttachmentUploadDeps & TicketDeps,
): Promise<Result<CompleteAttachmentUploadResult>> {
  const ticket = await writableTicket(cmd.ticketId, cmd.actor, deps);
  if (!ticket.isSuccess) return Result.fail(ticket.error);
  const snap = ticket.value.toSnapshot();
  return completeAttachmentUpload(
    { tenantId: snap.tenantId, userId: snap.agentTenantId, conversationId: snap.conversationId, fileId: cmd.fileId },
    deps,
  );
}

async function readAttachment<T>(
  cmd: SupportAttachmentCommand,
  deps: TicketDeps,
  action: string,
  read: (reader: { tenantId: string; userId: string; conversationId: string; fileId: string }) => Promise<Result<T>>,
): Promise<Result<T>> {
  const ticket = await deps.supportTickets.findById(cmd.ticketId);
  if (!ticket) return Result.fail(makeError('Support.NotFound', 'Support ticket not found.'));
  if (!canReadSupportChat(ticket, cmd.actor)) {
    await recordSupportRead(deps, cmd.actor, ticket, action, PlatformOperatorActionOutcomes.Denied);
    return Result.fail(makeError('Auth.Forbidden', 'Not allowed to read this support ticket.'));
  }
  const snap = ticket.toSnapshot();
  const isOpener = ticket.isOpenedBy(cmd.actor.userId, cmd.actor.tenantId);
  // CG-11: los archivos de un cliente no llegan a TaxOffix (pedidos viejos incluidos).
  if (!isOpener && ticket.withholdsClientFilesFromSupport) {
    await recordSupportRead(deps, cmd.actor, ticket, action, PlatformOperatorActionOutcomes.Denied);
    return Result.fail(makeError('Support.ClientAttachmentsWithheld', "Client files are not shared with TaxOffix support."));
  }
  // Quien abrió el ticket lee como él mismo; el lado de soporte, como el marcador «Support Team».
  const readerUserId = isOpener ? cmd.actor.userId : snap.agentTenantId;
  const result = await read({
    tenantId: snap.tenantId,
    userId: readerUserId,
    conversationId: snap.conversationId,
    fileId: cmd.fileId,
  });
  if (result.isSuccess) {
    await recordSupportRead(deps, cmd.actor, ticket, action, PlatformOperatorActionOutcomes.Succeeded, {
      fileId: cmd.fileId,
    });
  }
  return result;
}

async function writableTicket(
  ticketId: string,
  actor: SupportDeskActor,
  deps: TicketDeps,
): Promise<Result<SupportTicket>> {
  const ticket = await deps.supportTickets.findById(ticketId);
  if (!ticket) return Result.fail(makeError('Support.NotFound', 'Support ticket not found.'));
  if (ticket.status === SupportStatus.Closed) {
    return Result.fail(makeError('Support.Terminal', 'Cannot message a closed ticket; reopen it first.'));
  }
  if (!canWriteSupportChat(ticket, actor)) {
    return Result.fail(makeError('Auth.Forbidden', 'Claim the ticket before replying as support.'));
  }
  return Result.ok(ticket);
}
