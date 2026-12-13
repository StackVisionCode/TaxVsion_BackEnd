import { Result, makeError } from '../../domain/shared/result.js';
import type {
  OfficeChatConversation,
  OfficeChatExportReader,
  OfficeChatMessage,
} from '../ports/office-chat-export-reader.js';

/** Tope de mensajes de una exportación; por encima se pide a soporte. */
export const OFFICE_CHAT_EXPORT_MAX_MESSAGES = 500_000;
export const OFFICE_CHAT_EXPORT_PAGE_SIZE = 5_000;

export const OFFICE_CHAT_EXPORT_HEADERS = [
  'Conversation ID',
  'Conversation type',
  'Conversation title',
  'Participants',
  'Archived',
  'Message ID',
  'Sent at (UTC)',
  'Sender ID',
  'Sender',
  'Message type',
  'Text',
  'Attachment file ID',
  'Reply to message ID',
  'Edited',
  'Deleted',
] as const;

export interface OfficeChatExportAuditEntry {
  readonly export: 'communication.conversations';
  readonly tenantId: string;
  readonly userId: string;
  readonly outcome: 'granted' | 'denied.too_large';
  readonly rows: number;
  readonly correlationId: string;
}

export interface OfficeChatExport {
  readonly fileName: string;
  /** CSV con BOM UTF-8 y fin de línea CRLF, listo para Excel. */
  readonly content: string;
  readonly rows: number;
}

/**
 * CP-08 (D-45): todo el chat de la oficina del token en un CSV, para el TenantAdmin (también con la oficina cerrada
 * o bloqueada). Un mensaje borrado sale sin texto. Los archivos van en la exportación de archivos de la oficina.
 */
export async function exportOfficeConversations(
  query: { tenantId: string; userId: string; correlationId: string; now?: Date },
  deps: { officeChatExport: OfficeChatExportReader; audit: (entry: OfficeChatExportAuditEntry) => void },
): Promise<Result<OfficeChatExport>> {
  const audit = (outcome: OfficeChatExportAuditEntry['outcome'], rows: number) =>
    deps.audit({
      export: 'communication.conversations',
      tenantId: query.tenantId,
      userId: query.userId,
      outcome,
      rows,
      correlationId: query.correlationId,
    });
  const tooLarge = makeError(
    'Export.TooLarge',
    'The office has more chat messages than one export can hold. Contact support to get the full export.',
  );

  const total = await deps.officeChatExport.countMessages(query.tenantId);
  if (total > OFFICE_CHAT_EXPORT_MAX_MESSAGES) {
    audit('denied.too_large', total);
    return Result.fail(tooLarge);
  }

  const conversations = new Map(
    (await deps.officeChatExport.listConversations(query.tenantId)).map((c) => [c.id, c] as const),
  );
  const lines = [csvLine(OFFICE_CHAT_EXPORT_HEADERS)];
  let rows = 0;
  for (let skip = 0; ; skip += OFFICE_CHAT_EXPORT_PAGE_SIZE) {
    const page = await deps.officeChatExport.listMessages(query.tenantId, skip, OFFICE_CHAT_EXPORT_PAGE_SIZE);
    for (const message of page)
      lines.push(csvLine(messageRow(conversations.get(message.conversationId), message)));
    rows += page.length;
    // Si crece entre el conteo y la lectura, el tope se respeta igual.
    if (rows > OFFICE_CHAT_EXPORT_MAX_MESSAGES) {
      audit('denied.too_large', rows);
      return Result.fail(tooLarge);
    }
    if (page.length < OFFICE_CHAT_EXPORT_PAGE_SIZE) break;
  }

  audit('granted', rows);
  const stamp = (query.now ?? new Date()).toISOString().slice(0, 10).replaceAll('-', '');
  return Result.ok({ fileName: `chat-${stamp}.csv`, content: '﻿' + lines.join(''), rows });
}

function messageRow(
  conversation: OfficeChatConversation | undefined,
  message: OfficeChatMessage,
): (string | null)[] {
  return [
    message.conversationId,
    conversation?.kind ?? null,
    text(conversation?.title ?? null),
    text(conversation ? conversation.participantNames.join('; ') : null),
    conversation ? yesNo(conversation.isArchived) : null,
    message.id,
    utc(message.createdAtUtc),
    message.senderId,
    text(message.senderDisplayName),
    message.kind,
    message.isDeleted ? null : text(message.body),
    message.isDeleted ? null : message.attachmentFileId,
    message.replyToMessageId,
    yesNo(message.isEdited),
    yesNo(message.isDeleted),
  ];
}

const yesNo = (value: boolean) => (value ? 'yes' : 'no');

const utc = (value: Date) => value.toISOString().replace(/\.\d{3}Z$/, 'Z');

/** Texto libre que empieza como fórmula se neutraliza para que una hoja de cálculo no lo ejecute. */
function text(value: string | null): string | null {
  return value && /^[=+\-@\t\r]/.test(value) ? `'${value}` : value;
}

/** RFC 4180: comillas solo si hace falta, y fin de línea CRLF. */
function csvLine(cells: readonly (string | null)[]): string {
  return (
    cells
      .map((cell) => {
        if (!cell) return '';
        return /[",\r\n]/.test(cell) ? `"${cell.replaceAll('"', '""')}"` : cell;
      })
      .join(',') + '\r\n'
  );
}
