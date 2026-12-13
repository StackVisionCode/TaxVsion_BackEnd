import type { FileDeletionRequester, FileDeletionTarget } from '../ports/file-deletion-requester.js';

/** Adjunto original (no reenvío) de un mensaje que vence. */
export interface ExpiredAttachment {
  readonly conversationId: string;
  readonly fileId: string;
  readonly audioDurationMs: number | null;
}

/** F2-02 (CP-15): lo que la purga de mensajes necesita de la base. */
export interface ExpiredMessageStore {
  listExpiredAttachments(tenantId: string, cutoff: Date): Promise<ExpiredAttachment[]>;
  /** Archivos que algún mensaje que se queda (más nuevo, p. ej. un reenvío) sigue usando. */
  fileIdsStillUsed(tenantId: string, cutoff: Date, fileIds: readonly string[]): Promise<Set<string>>;
  deleteExpired(tenantId: string, cutoff: Date): Promise<number>;
  /** D-11: lo que borraría la purga (simulación). */
  countExpired(tenantId: string, cutoff: Date): Promise<number>;
}

const REQUEST_BATCH = 200;

/**
 * F2-02 (CP-15): borra los mensajes vencidos de una oficina y, antes, pide a CloudStorage mandar sus
 * archivos a la papelera. Si el borrado falla, el siguiente tick repite el pedido sin efecto extra.
 */
export async function purgeExpiredTenantMessages(
  tenantId: string,
  cutoff: Date,
  deps: { store: ExpiredMessageStore; fileDeletion?: FileDeletionRequester | undefined; dryRun?: boolean | undefined },
): Promise<number> {
  // D-11: en simulación solo cuenta; no pide borrar archivos ni borra mensajes.
  if (deps.dryRun) return deps.store.countExpired(tenantId, cutoff);
  if (deps.fileDeletion) {
    const expired = await deps.store.listExpiredAttachments(tenantId, cutoff);
    const kept = expired.length > 0 ? await deps.store.fileIdsStillUsed(tenantId, cutoff, expired.map((a) => a.fileId)) : new Set<string>();
    const files: FileDeletionTarget[] = expired
      .filter((a) => !kept.has(a.fileId))
      .map((a) => ({
        fileId: a.fileId,
        ownerType: 'Communication',
        ownerId: a.conversationId,
        folderType: a.audioDurationMs !== null ? 'VoiceNotes' : 'Other',
      }));
    for (let i = 0; i < files.length; i += REQUEST_BATCH) {
      await deps.fileDeletion.requestDeletion({
        tenantId,
        sourceReferenceId: tenantId,
        reason: 'retention',
        correlationId: `chat-retention:${tenantId}:${cutoff.toISOString()}`,
        files: files.slice(i, i + REQUEST_BATCH),
      });
    }
  }
  return deps.store.deleteExpired(tenantId, cutoff);
}
