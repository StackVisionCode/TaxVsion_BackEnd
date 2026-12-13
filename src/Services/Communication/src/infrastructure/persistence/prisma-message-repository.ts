import { messageLinkRows } from './message-link-rows.js';
import type { PrismaClient } from '@prisma/client';
import { Message, type MessageSnapshot } from '../../domain/conversations/message.js';
import type { MessageReaction, MessageReactionSnapshot } from '../../domain/conversations/message-reaction.js';
import { randomUUID } from 'node:crypto';
import type { MessageEditRecord, MessageRepository } from '../../application/ports/message-repository.js';
import { toDomainMessage } from './conversation-mapper.js';
import { openStoredText, sealStoredText, sealStoredTranscript } from './transcript-storage.js';

/**
 * Repositorio dedicado a mutaciones sobre un mensaje individual (edit/delete)
 * y a batches de receipts. Vive aparte del conversation-repo para evitar cargar
 * el aggregate completo cuando solo hay que tocar una fila.
 *
 * `markBatchRead` cierra el N+1 del legacy con un unico UPDATE.
 * `recordDelivered` usa `createMany` con `skipDuplicates` — evita el upsert
 * per-message que el legacy hacia al connect (patch de reconexion masiva).
 */
// F3-01 (D-66): cuántas notas de voz recientes se revisan al buscar en su transcripción cifrada.
const VOICE_NOTE_SEARCH_WINDOW = 500;

export class PrismaMessageRepository implements MessageRepository {
  constructor(private readonly prisma: PrismaClient) {}

  /**
   * Reintenta una operación ante un deadlock/write-conflict de SQL Server (Prisma P2034), que es
   * TRANSITORIO — el propio Prisma pide reintentar. Sin esto, dos `mark_read` concurrentes sobre los
   * mismos receipts se pisaban y el throw subía sin capturar hasta el handler de socket → unhandled
   * rejection → **caída de TODO el servicio**. Backoff corto y creciente; tras agotar, re-lanza.
   */
  private async runWithDeadlockRetry<T>(op: () => Promise<T>, attempts = 4): Promise<T> {
    for (let i = 1; ; i++) {
      try {
        return await op();
      } catch (err) {
        const code = (err as { code?: unknown }).code;
        if (code === 'P2034' && i < attempts) {
          await new Promise((resolve) => setTimeout(resolve, 20 * i));
          continue;
        }
        throw err;
      }
    }
  }

  async findById(tenantId: string, messageId: string): Promise<Message | null> {
    const row = await this.prisma.message.findFirst({
      where: { Id: messageId, TenantId: tenantId },
    });
    return row ? Message.rehydrate(toDomainMessage(row)) : null;
  }

  async update(tenantId: string, message: Message): Promise<void> {
    const snapshot = message.toSnapshot();
    await this.prisma.message.update({
      where: { Id: snapshot.id },
      data: {
        Body: snapshot.body,
        IsEdited: snapshot.isEdited,
        EditedAtUtc: snapshot.editedAtUtc,
        IsDeleted: snapshot.isDeleted,
        DeletedAtUtc: snapshot.deletedAtUtc,
        IsPinned: snapshot.isPinned,
        PinnedAtUtc: snapshot.pinnedAtUtc,
        PinnedByUserId: snapshot.pinnedByUserId,
        TranscriptText: sealStoredTranscript(snapshot.transcriptText),
        TranscriptState: snapshot.transcriptState ?? null,
        TranscriptLanguage: snapshot.transcriptLanguage ?? null,
        EditCount: snapshot.editCount ?? 0,
        TenantId: tenantId,
      },
    });
  }

  async recordEdit(tenantId: string, message: Message, edit: MessageEditRecord): Promise<void> {
    const snapshot = message.toSnapshot();
    // Mensaje y versión anterior en la misma transacción: el historial nunca queda a medias.
    // F8d (T-16): los enlaces se reescriben con el texto nuevo.
    const links = messageLinkRows(snapshot);
    await this.prisma.$transaction([
      this.prisma.messageLink.deleteMany({ where: { MessageId: snapshot.id } }),
      ...(links.length > 0 ? [this.prisma.messageLink.createMany({ data: links })] : []),
      this.prisma.message.update({
        where: { Id: snapshot.id },
        data: { Body: snapshot.body, IsEdited: snapshot.isEdited, EditedAtUtc: snapshot.editedAtUtc, EditCount: snapshot.editCount ?? 0 },
      }),
      this.prisma.messageEdit.create({
        data: {
          Id: randomUUID(),
          MessageId: snapshot.id,
          TenantId: tenantId,
          Revision: edit.revision,
          // CG-05: la versión anterior se guarda cifrada.
          PreviousBody: sealStoredText(edit.previousBody),
          EditedByUserId: edit.editedByUserId,
          EditedAtUtc: edit.editedAtUtc,
        },
      }),
    ]);
  }

  async countAttachmentsBySender(tenantId: string, conversationId: string, senderId: string): Promise<number> {
    return this.prisma.message.count({
      where: { TenantId: tenantId, ConversationId: conversationId, SenderId: senderId, Kind: 'Attachment' },
    });
  }

  async countActiveByAttachment(tenantId: string, fileId: string): Promise<number> {
    return this.prisma.message.count({ where: { TenantId: tenantId, AttachmentFileId: fileId, IsDeleted: false } });
  }

  async findForwardWithAttachment(tenantId: string, conversationId: string, fileId: string): Promise<Message | null> {
    const row = await this.prisma.message.findFirst({
      where: {
        TenantId: tenantId,
        ConversationId: conversationId,
        AttachmentFileId: fileId,
        ForwardedFromMessageId: { not: null },
        IsDeleted: false,
      },
      orderBy: { CreatedAtUtc: 'desc' },
    });
    return row ? Message.rehydrate(toDomainMessage(row)) : null;
  }

  async deleteEdits(tenantId: string, messageId: string): Promise<void> {
    await this.prisma.messageEdit.deleteMany({ where: { TenantId: tenantId, MessageId: messageId } });
  }

  async listEdits(tenantId: string, messageId: string): Promise<MessageEditRecord[]> {
    const rows = await this.prisma.messageEdit.findMany({
      where: { TenantId: tenantId, MessageId: messageId },
      orderBy: { Revision: 'asc' },
    });
    // CG-05: una versión que no se puede descifrar no se muestra (nunca el cifrado).
    return rows.flatMap((r) => {
      const previousBody = openStoredText(r.PreviousBody, 'A message edit version');
      if (previousBody === null) return [];
      return [{ revision: r.Revision, previousBody, editedByUserId: r.EditedByUserId, editedAtUtc: r.EditedAtUtc }];
    });
  }

  async insertForwarded(_tenantId: string, message: Message): Promise<void> {
    const m = message.toSnapshot();
    await this.prisma.message.create({
      data: {
        Id: m.id,
        ConversationId: m.conversationId,
        TenantId: m.tenantId,
        SenderId: m.senderId,
        SenderDisplayName: m.senderDisplayName,
        Kind: m.kind,
        Body: m.body,
        AttachmentFileId: m.attachmentFileId,
        ReplyToMessageId: m.replyToMessageId,
        ForwardedFromMessageId: m.forwardedFromMessageId,
        IsEdited: m.isEdited,
        IsDeleted: m.isDeleted,
        IsPinned: m.isPinned,
        PinnedAtUtc: m.pinnedAtUtc,
        PinnedByUserId: m.pinnedByUserId,
        DeletedAtUtc: m.deletedAtUtc,
        CreatedAtUtc: m.createdAtUtc,
        EditedAtUtc: m.editedAtUtc,
        AudioDurationMs: m.audioDurationMs,
        AudioWaveform: m.audioWaveform,
        TranscriptText: sealStoredTranscript(m.transcriptText),
        TranscriptState: m.transcriptState ?? null,
        TranscriptLanguage: m.transcriptLanguage ?? null,
        SystemKind: m.systemKind ?? null,
      },
    });
    const links = messageLinkRows(m);
    if (links.length > 0) await this.prisma.messageLink.createMany({ data: links });
    await this.prisma.conversation.update({
      where: { Id: m.conversationId },
      data: { LastMessageAtUtc: m.createdAtUtc, UpdatedAtUtc: m.createdAtUtc },
    });
  }

  async addReaction(reaction: MessageReaction): Promise<{ wasNew: boolean }> {
    const s = reaction.toSnapshot();
    try {
      await this.prisma.messageReaction.create({
        data: {
          Id: s.id,
          MessageId: s.messageId,
          TenantId: s.tenantId,
          UserId: s.userId,
          Emoji: s.emoji,
          CreatedAtUtc: s.createdAtUtc,
        },
      });
      return { wasNew: true };
    } catch (err) {
      // P2002 = unique constraint violation → ya existe la reaction. Idempotente.
      const code = (err as { code?: string }).code;
      if (code === 'P2002') return { wasNew: false };
      throw err;
    }
  }

  async removeReaction(input: {
    tenantId: string;
    messageId: string;
    userId: string;
    emoji: string;
  }): Promise<{ wasPresent: boolean }> {
    const result = await this.prisma.messageReaction.deleteMany({
      where: {
        MessageId: input.messageId,
        TenantId: input.tenantId,
        UserId: input.userId,
        Emoji: input.emoji,
      },
    });
    return { wasPresent: result.count > 0 };
  }

  /** F8d (T-26): reacciones de una página de mensajes en una sola consulta. */
  async listReactionsByMessages(tenantId: string, messageIds: readonly string[]): Promise<MessageReactionSnapshot[]> {
    if (messageIds.length === 0) return [];
    const rows = await this.prisma.messageReaction.findMany({
      where: { TenantId: tenantId, MessageId: { in: [...messageIds] } },
      orderBy: { CreatedAtUtc: 'asc' },
    });
    return rows.map((r) => ({ id: r.Id, messageId: r.MessageId, tenantId: r.TenantId, userId: r.UserId, emoji: r.Emoji, createdAtUtc: r.CreatedAtUtc }));
  }

  async listReactionsByMessage(tenantId: string, messageId: string): Promise<MessageReactionSnapshot[]> {
    const rows = await this.prisma.messageReaction.findMany({
      where: { TenantId: tenantId, MessageId: messageId },
      orderBy: { CreatedAtUtc: 'asc' },
    });
    return rows.map((r) => ({
      id: r.Id,
      messageId: r.MessageId,
      tenantId: r.TenantId,
      userId: r.UserId,
      emoji: r.Emoji,
      createdAtUtc: r.CreatedAtUtc,
    }));
  }

  async searchByBody(input: {
    tenantId: string;
    conversationId: string;
    query: string;
    limit: number;
    notBeforeUtc?: Date | null;
  }): Promise<MessageSnapshot[]> {
    const scope = {
      TenantId: input.tenantId,
      ConversationId: input.conversationId,
      IsDeleted: false,
      ...(input.notBeforeUtc ? { CreatedAtUtc: { gte: input.notBeforeUtc } } : {}),
    };
    const byBody = await this.prisma.message.findMany({
      where: { ...scope, Body: { contains: input.query } },
      orderBy: { CreatedAtUtc: 'desc' },
      take: input.limit,
    });
    // F7 (INV-14 H-7): las notas de voz se encuentran por su transcript. F3-01 (D-66): va cifrado, así que se
    // busca en memoria entre las notas de voz más recientes de la conversación.
    const voiceNotes = await this.prisma.message.findMany({
      where: { ...scope, TranscriptText: { not: null } },
      orderBy: { CreatedAtUtc: 'desc' },
      take: VOICE_NOTE_SEARCH_WINDOW,
    });
    const needle = input.query.toLocaleLowerCase();
    const byTranscript = voiceNotes
      .map(toDomainMessage)
      .filter((m) => m.transcriptText?.toLocaleLowerCase().includes(needle));
    const merged = new Map<string, MessageSnapshot>();
    for (const m of [...byBody.map(toDomainMessage), ...byTranscript]) merged.set(m.id, m);
    return [...merged.values()]
      .sort((a, b) => b.createdAtUtc.getTime() - a.createdAtUtc.getTime())
      .slice(0, input.limit);
  }

  async markBatchRead(input: {
    tenantId: string;
    conversationId: string;
    userId: string;
    lastReadMessageId: string;
    now: Date;
  }): Promise<{ markedCount: number }> {
    const cutoff = await this.prisma.message.findFirst({
      where: {
        Id: input.lastReadMessageId,
        TenantId: input.tenantId,
        ConversationId: input.conversationId,
      },
      select: { CreatedAtUtc: true },
    });
    if (!cutoff) return { markedCount: 0 };

    const targetMessageIds = await this.prisma.message.findMany({
      where: {
        TenantId: input.tenantId,
        ConversationId: input.conversationId,
        SenderId: { not: input.userId },
        IsDeleted: false,
        CreatedAtUtc: { lte: cutoff.CreatedAtUtc },
      },
      select: { Id: true },
    });
    if (targetMessageIds.length === 0) return { markedCount: 0 };

    // SQL Server no soporta `skipDuplicates`. Estrategia idempotente:
    //   1) buscar los receipts existentes de este usuario en los ids objetivo;
    //   2) createMany solo con los que faltan;
    //   3) updateMany para marcar ReadAtUtc en los que estan pero sin leer.
    await this.runWithDeadlockRetry(() =>
      this.prisma.$transaction(async (tx) => {
        for (const chunk of chunks(targetMessageIds, 200)) {
          const ids = chunk.map((m) => m.Id);
          const existing = await tx.messageReceipt.findMany({
          where: { UserId: input.userId, TenantId: input.tenantId, MessageId: { in: ids } },
          select: { MessageId: true },
        });
        const existingSet = new Set(existing.map((r) => r.MessageId));
        const missing = ids.filter((id) => !existingSet.has(id));
        if (missing.length > 0) {
          await tx.messageReceipt.createMany({
            data: missing.map((id) => ({
              MessageId: id,
              UserId: input.userId,
              TenantId: input.tenantId,
              DeliveredAtUtc: input.now,
              ReadAtUtc: input.now,
            })),
          });
        }
        await tx.messageReceipt.updateMany({
          where: {
            UserId: input.userId,
            TenantId: input.tenantId,
            MessageId: { in: ids },
            ReadAtUtc: null,
          },
          data: { ReadAtUtc: input.now },
        });
      }
      }),
    );
    return { markedCount: targetMessageIds.length };
  }

  async recordDelivered(input: {
    tenantId: string;
    conversationId: string;
    messageIds: readonly string[];
    userId: string;
    now: Date;
  }): Promise<void> {
    if (input.messageIds.length === 0) return;
    for (const chunk of chunks([...input.messageIds], 200)) {
      const existing = await this.prisma.messageReceipt.findMany({
        where: { UserId: input.userId, TenantId: input.tenantId, MessageId: { in: chunk } },
        select: { MessageId: true },
      });
      const existingSet = new Set(existing.map((r) => r.MessageId));
      const missing = chunk.filter((id) => !existingSet.has(id));
      if (missing.length === 0) continue;
      await this.prisma.messageReceipt.createMany({
        data: missing.map((id) => ({
          MessageId: id,
          UserId: input.userId,
          TenantId: input.tenantId,
          DeliveredAtUtc: input.now,
        })),
      });
    }
  }

  async markBatchDelivered(input: {
    tenantId: string;
    conversationId: string;
    userId: string;
    upToMessageId: string;
    now: Date;
  }): Promise<{ markedCount: number }> {
    const cutoff = await this.prisma.message.findFirst({
      where: { Id: input.upToMessageId, TenantId: input.tenantId, ConversationId: input.conversationId },
      select: { CreatedAtUtc: true },
    });
    if (!cutoff) return { markedCount: 0 };

    const targetMessageIds = await this.prisma.message.findMany({
      where: {
        TenantId: input.tenantId,
        ConversationId: input.conversationId,
        SenderId: { not: input.userId },
        IsDeleted: false,
        CreatedAtUtc: { lte: cutoff.CreatedAtUtc },
      },
      select: { Id: true },
    });
    if (targetMessageIds.length === 0) return { markedCount: 0 };

    // Idempotente y delivered-only (NO toca ReadAtUtc): createMany solo los que faltan.
    // Un receipt existente ya tiene DeliveredAtUtc (read setea ambos), así que no hay update.
    await this.runWithDeadlockRetry(() =>
      this.prisma.$transaction(async (tx) => {
        for (const chunk of chunks(targetMessageIds, 200)) {
          const ids = chunk.map((m) => m.Id);
          const existing = await tx.messageReceipt.findMany({
          where: { UserId: input.userId, TenantId: input.tenantId, MessageId: { in: ids } },
          select: { MessageId: true },
        });
        const existingSet = new Set(existing.map((r) => r.MessageId));
        const missing = ids.filter((id) => !existingSet.has(id));
        if (missing.length > 0) {
          await tx.messageReceipt.createMany({
            data: missing.map((id) => ({
              MessageId: id,
              UserId: input.userId,
              TenantId: input.tenantId,
              DeliveredAtUtc: input.now,
            })),
          });
        }
      }
      }),
    );
    return { markedCount: targetMessageIds.length };
  }

  async markPendingDeliveredForConversations(input: {
    tenantId: string;
    userId: string;
    conversationIds: readonly string[];
    now: Date;
  }): Promise<{ conversationId: string; upToMessageId: string; markedCount: number }[]> {
    if (input.conversationIds.length === 0) return [];

    // Candidatos: mensajes entrantes (no míos), no borrados, SIN receipt aún de este usuario, en sus
    // conversaciones. El filtro `Receipts: none` hace barata la reconexión (churn del tunnel): en un
    // socket que ya sincronizó, el set queda vacío en vez de traer todo el historial cada vez.
    const candidates = await this.prisma.message.findMany({
      where: {
        TenantId: input.tenantId,
        ConversationId: { in: [...input.conversationIds] },
        SenderId: { not: input.userId },
        IsDeleted: false,
        Receipts: { none: { UserId: input.userId } },
      },
      select: { Id: true, ConversationId: true, CreatedAtUtc: true },
    });
    if (candidates.length === 0) return [];

    // Por conversación con marcas NUEVAS: el mensaje más reciente entregado (para el receipt) + conteo.
    const perConv = new Map<string, { upToMessageId: string; upToCreatedAt: Date; markedCount: number }>();
    await this.prisma.$transaction(async (tx) => {
      for (const chunk of chunks(candidates, 200)) {
        const ids = chunk.map((m) => m.Id);
        // Un receipt existente ya implica entregado (read setea ambos) → se omite (idempotente).
        const existing = await tx.messageReceipt.findMany({
          where: { UserId: input.userId, TenantId: input.tenantId, MessageId: { in: ids } },
          select: { MessageId: true },
        });
        const existingSet = new Set(existing.map((r) => r.MessageId));
        const missing = chunk.filter((m) => !existingSet.has(m.Id));
        if (missing.length === 0) continue;
        await tx.messageReceipt.createMany({
          data: missing.map((m) => ({
            MessageId: m.Id,
            UserId: input.userId,
            TenantId: input.tenantId,
            DeliveredAtUtc: input.now,
          })),
        });
        for (const m of missing) {
          const cur = perConv.get(m.ConversationId);
          if (!cur) {
            perConv.set(m.ConversationId, { upToMessageId: m.Id, upToCreatedAt: m.CreatedAtUtc, markedCount: 1 });
          } else {
            cur.markedCount += 1;
            if (m.CreatedAtUtc > cur.upToCreatedAt) {
              cur.upToMessageId = m.Id;
              cur.upToCreatedAt = m.CreatedAtUtc;
            }
          }
        }
      }
    });

    return [...perConv.entries()].map(([conversationId, v]) => ({
      conversationId,
      upToMessageId: v.upToMessageId,
      markedCount: v.markedCount,
    }));
  }

  async receiptsForOwnMessages(input: {
    tenantId: string;
    ownerUserId: string;
    messageIds: readonly string[];
  }): Promise<Map<string, { deliveredAtUtc: Date | null; readAtUtc: Date | null }>> {
    const result = new Map<string, { deliveredAtUtc: Date | null; readAtUtc: Date | null }>();
    if (input.messageIds.length === 0) return result;
    for (const chunk of chunks([...input.messageIds], 200)) {
      // Receipts de los OTROS participantes (UserId != dueño) para estos mensajes.
      const rows = await this.prisma.messageReceipt.findMany({
        where: { TenantId: input.tenantId, MessageId: { in: chunk }, UserId: { not: input.ownerUserId } },
        select: { MessageId: true, DeliveredAtUtc: true, ReadAtUtc: true },
      });
      for (const r of rows) {
        const acc = result.get(r.MessageId) ?? { deliveredAtUtc: null, readAtUtc: null };
        // Agrega el MÁS RECIENTE (en 1:1 es el único; sirve para pintar el cotejo).
        if (r.DeliveredAtUtc && (!acc.deliveredAtUtc || r.DeliveredAtUtc > acc.deliveredAtUtc)) {
          acc.deliveredAtUtc = r.DeliveredAtUtc;
        }
        if (r.ReadAtUtc && (!acc.readAtUtc || r.ReadAtUtc > acc.readAtUtc)) {
          acc.readAtUtc = r.ReadAtUtc;
        }
        result.set(r.MessageId, acc);
      }
    }
    return result;
  }

  async listByIds(tenantId: string, ids: readonly string[]): Promise<MessageSnapshot[]> {
    if (ids.length === 0) return [];
    const rows = await this.prisma.message.findMany({
      where: { TenantId: tenantId, Id: { in: [...ids] } },
    });
    return rows.map(toDomainMessage);
  }
}

function* chunks<T>(items: T[], size: number): Generator<T[]> {
  for (let i = 0; i < items.length; i += size) yield items.slice(i, i + size);
}
