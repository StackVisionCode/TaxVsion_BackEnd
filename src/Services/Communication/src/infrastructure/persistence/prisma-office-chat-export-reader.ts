import type { PrismaClient } from '@prisma/client';
import type {
  OfficeChatConversation,
  OfficeChatExportReader,
  OfficeChatMessage,
} from '../../application/ports/office-chat-export-reader.js';

/** CP-08: todo el chat de una oficina para su exportación, filtrado siempre por tenant. Solo lectura. */
export class PrismaOfficeChatExportReader implements OfficeChatExportReader {
  constructor(private readonly prisma: PrismaClient) {}

  countMessages(tenantId: string): Promise<number> {
    return this.prisma.message.count({ where: { TenantId: tenantId } });
  }

  async listConversations(tenantId: string): Promise<readonly OfficeChatConversation[]> {
    const rows = await this.prisma.conversation.findMany({
      where: { TenantId: tenantId },
      select: {
        Id: true,
        Kind: true,
        Title: true,
        IsArchived: true,
        CreatedAtUtc: true,
        Participants: { select: { DisplayName: true }, orderBy: { JoinedAtUtc: 'asc' } },
      },
    });
    return rows.map((row) => ({
      id: row.Id,
      kind: row.Kind,
      title: row.Title,
      isArchived: row.IsArchived,
      createdAtUtc: row.CreatedAtUtc,
      participantNames: row.Participants.map((p) => p.DisplayName),
    }));
  }

  async listMessages(tenantId: string, skip: number, take: number): Promise<readonly OfficeChatMessage[]> {
    const rows = await this.prisma.message.findMany({
      where: { TenantId: tenantId },
      orderBy: [{ ConversationId: 'asc' }, { CreatedAtUtc: 'asc' }, { Id: 'asc' }],
      skip,
      take,
      select: {
        Id: true,
        ConversationId: true,
        SenderId: true,
        SenderDisplayName: true,
        Kind: true,
        Body: true,
        AttachmentFileId: true,
        ReplyToMessageId: true,
        IsEdited: true,
        IsDeleted: true,
        CreatedAtUtc: true,
      },
    });
    return rows.map((row) => ({
      id: row.Id,
      conversationId: row.ConversationId,
      senderId: row.SenderId,
      senderDisplayName: row.SenderDisplayName,
      kind: row.Kind,
      body: row.Body,
      attachmentFileId: row.AttachmentFileId,
      replyToMessageId: row.ReplyToMessageId,
      isEdited: row.IsEdited,
      isDeleted: row.IsDeleted,
      createdAtUtc: row.CreatedAtUtc,
    }));
  }
}
