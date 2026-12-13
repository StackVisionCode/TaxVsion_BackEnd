import type { PrismaClient } from '@prisma/client';
import { SEALED_TRANSCRIPT_PREFIX } from '../infrastructure/security/transcript-text-cipher.js';
import {
  sealStoredText,
  sealStoredTranscript,
  transcriptStorageCipher,
} from '../infrastructure/persistence/transcript-storage.js';

/**
 * F3-01 (D-66): cifra las transcripciones de notas de voz que quedaron en claro. Por lotes, una sola vez;
 * lo que ya va cifrado no se toca. Sin clave no hace nada.
 */
export async function encryptVoiceNoteTranscripts(
  prisma: PrismaClient,
  options: { batchSize?: number; tenantId?: string } = {},
): Promise<number> {
  const batchSize = options.batchSize ?? 200;
  if (!transcriptStorageCipher()) return 0;
  let total = 0;
  for (;;) {
    const rows = await prisma.message.findMany({
      where: {
        ...(options.tenantId ? { TenantId: options.tenantId } : {}),
        TranscriptText: { not: null },
        NOT: { TranscriptText: { startsWith: SEALED_TRANSCRIPT_PREFIX } },
      },
      select: { Id: true, TranscriptText: true },
      orderBy: { Id: 'asc' },
      take: batchSize,
    });
    if (rows.length === 0) return total;
    for (const row of rows) {
      await prisma.message.updateMany({
        // Solo si nadie la cambió mientras tanto.
        where: { Id: row.Id, TranscriptText: row.TranscriptText },
        data: { TranscriptText: sealStoredTranscript(row.TranscriptText) },
      });
    }
    total += rows.length;
  }
}

/**
 * CG-05: igual para las versiones anteriores de los mensajes editados (MessageEdit.PreviousBody) que
 * quedaron en claro. Mismo criterio: por lotes, lo cifrado no se toca y sin clave no hace nada.
 */
export async function encryptMessageEditVersions(
  prisma: PrismaClient,
  options: { batchSize?: number; tenantId?: string } = {},
): Promise<number> {
  const batchSize = options.batchSize ?? 200;
  if (!transcriptStorageCipher()) return 0;
  let total = 0;
  for (;;) {
    const rows = await prisma.messageEdit.findMany({
      where: {
        ...(options.tenantId ? { TenantId: options.tenantId } : {}),
        NOT: { PreviousBody: { startsWith: SEALED_TRANSCRIPT_PREFIX } },
      },
      select: { Id: true, PreviousBody: true },
      orderBy: { Id: 'asc' },
      take: batchSize,
    });
    if (rows.length === 0) return total;
    for (const row of rows) {
      await prisma.messageEdit.updateMany({
        where: { Id: row.Id, PreviousBody: row.PreviousBody },
        data: { PreviousBody: sealStoredText(row.PreviousBody) },
      });
    }
    total += rows.length;
  }
}
