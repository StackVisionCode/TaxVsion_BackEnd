import type { PrismaClient } from '@prisma/client';
import type { ExpiredAttachment, ExpiredMessageStore } from '../../application/use-cases/chat-message-retention.js';

/** F2-02 (CP-15): lecturas y borrado de la purga de mensajes por antigüedad. */
export class PrismaExpiredMessageStore implements ExpiredMessageStore {
  constructor(private readonly prisma: PrismaClient) {}

  async listExpiredAttachments(tenantId: string, cutoff: Date): Promise<ExpiredAttachment[]> {
    const rows = await this.prisma.message.findMany({
      where: {
        TenantId: tenantId,
        CreatedAtUtc: { lt: cutoff },
        Kind: 'Attachment',
        AttachmentFileId: { not: null },
        ForwardedFromMessageId: null,
      },
      select: { ConversationId: true, AttachmentFileId: true, AudioDurationMs: true },
    });
    return rows.map((r) => ({
      conversationId: r.ConversationId,
      fileId: r.AttachmentFileId as string,
      audioDurationMs: r.AudioDurationMs,
    }));
  }

  async fileIdsStillUsed(tenantId: string, cutoff: Date, fileIds: readonly string[]): Promise<Set<string>> {
    const used = new Set<string>();
    // Lotes chicos: SQL Server limita los parámetros por consulta.
    for (let i = 0; i < fileIds.length; i += 1000) {
      const rows = await this.prisma.message.findMany({
        where: {
          TenantId: tenantId,
          CreatedAtUtc: { gte: cutoff },
          IsDeleted: false,
          AttachmentFileId: { in: fileIds.slice(i, i + 1000) },
        },
        select: { AttachmentFileId: true },
      });
      for (const r of rows) if (r.AttachmentFileId) used.add(r.AttachmentFileId);
    }
    return used;
  }

  async countExpired(tenantId: string, cutoff: Date): Promise<number> {
    return this.prisma.message.count({ where: { TenantId: tenantId, CreatedAtUtc: { lt: cutoff } } });
  }

  async deleteExpired(tenantId: string, cutoff: Date): Promise<number> {
    const result = await this.prisma.message.deleteMany({ where: { TenantId: tenantId, CreatedAtUtc: { lt: cutoff } } });
    return result.count;
  }
}
