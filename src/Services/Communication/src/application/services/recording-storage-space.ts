import { Result, makeError } from '../../domain/shared/result.js';
import type { StorageSpaceReader } from '../ports/storage-space-reader.js';

/** Un minuto al tope de calidad del recorder (1500 kbps de video + 128 de audio). */
const BYTES_PER_RECORDED_MINUTE = ((1500 + 128) * 1000 * 60) / 8;
const LOW_SPACE_MINUTES = 60;

export interface RecordingSpace {
  /** Minutos que caben, cuando queda poco; ausente si hay de sobra o no se sabe. */
  readonly storageMinutesLeft?: number;
}

/** Antes de pedir el consentimiento: sin espacio no se graba; con poco, se avisa a quien la pide. */
export async function checkRecordingSpace(
  deps: { readonly storageSpace?: StorageSpaceReader | undefined },
  tenantId: string,
): Promise<Result<RecordingSpace>> {
  const space = await deps.storageSpace?.read(tenantId);
  if (!space) return Result.ok({});
  if (space.isSuspended) {
    return Result.fail(makeError('StorageQuota.Suspended', 'Your office storage is suspended, so the recording could not be saved.'));
  }
  const minutes = Math.floor(space.availableBytes / BYTES_PER_RECORDED_MINUTE);
  if (minutes < 1) {
    return Result.fail(makeError('StorageQuota.Exceeded', 'Your office storage is full, so the recording could not be saved.'));
  }
  return Result.ok(minutes < LOW_SPACE_MINUTES ? { storageMinutesLeft: minutes } : {});
}
