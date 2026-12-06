import type {
  OperationsPageRequest,
  RecordingOperationRow,
  RecordingOperationsReader,
  TenantRecordingBytesRow,
  TranscriptOperationRow,
  TranscriptQueueProbe,
} from '../ports/recording-operations-reader.js';

/**
 * V2-F8-L04 (CQRS): listados de operación de grabaciones y transcripts para la consola de plataforma.
 * Cada vista se arma campo por campo: lo que el lector traiga de más nunca llega a la respuesta.
 */

export const OPERATIONS_DEFAULT_TAKE = 50;
export const OPERATIONS_MAX_TAKE = 100;
export const STUCK_COMPOSING_DEFAULT_MINUTES = 60;
const DEFAULT_TRACKS_RETENTION_DAYS = 7;
const MINUTE_MS = 60_000;
const DAY_MS = 86_400_000;

export interface OperationsPageView<T> {
  readonly total: number;
  readonly skip: number;
  readonly take: number;
  readonly items: readonly T[];
}

export interface RecordingOperationView {
  readonly sessionId: string;
  readonly tenantId: string;
  readonly scope: string;
  readonly scopeId: string;
  readonly sequence: number;
  readonly state: string;
  readonly captureMode: string;
  readonly failureReason: string | null;
  readonly requestedAtUtc: string;
  readonly startedAtUtc: string | null;
  readonly stoppedAtUtc: string | null;
  readonly composingSinceUtc: string | null;
  readonly composedAtUtc: string | null;
  readonly readyAtUtc: string | null;
  readonly tracksPurgedAtUtc: string | null;
  readonly durationSeconds: number | null;
  readonly composedSizeBytes: number | null;
}

export interface StuckRecordingView extends RecordingOperationView {
  readonly composingMinutes: number;
}

export interface TenantRecordingBytesView {
  readonly tenantId: string;
  readonly recordings: number;
  readonly composedBytes: number;
  readonly recordingsWithoutSize: number;
}

export interface TranscriptOperationView {
  readonly transcriptId: string;
  readonly tenantId: string;
  readonly scope: string;
  readonly scopeId: string;
  readonly recordingSessionId: string | null;
  readonly state: string;
  readonly failureReason: string | null;
  readonly createdAtUtc: string;
  readonly completedAtUtc: string | null;
  readonly durationSeconds: number | null;
}

export interface TranscriptQueueView {
  readonly queue: {
    readonly name: string | null;
    readonly status: 'ok' | 'unavailable';
    readonly ready: number | null;
    readonly consumers: number | null;
    readonly deadLetterReady: number | null;
  };
  readonly transcripts: { readonly processing: number; readonly oldestProcessingSinceUtc: string | null };
}

export interface RecordingOperationsDeps {
  readonly recordingOperations: RecordingOperationsReader;
}

// Los motivos son códigos (CompositionTimeout, RecorderUnavailable...); un texto libre podría traer rutas o nombres.
const FAILURE_CODE = /^[A-Za-z][A-Za-z0-9_.:-]{0,63}$/;

export function failureCode(reason: string | null): string | null {
  if (reason === null || reason === '') return null;
  return FAILURE_CODE.test(reason) ? reason : 'Other';
}

const iso = (d: Date | null): string | null => (d ? d.toISOString() : null);

function recordingView(r: RecordingOperationRow): RecordingOperationView {
  return {
    sessionId: r.id,
    tenantId: r.tenantId,
    scope: r.scope,
    scopeId: r.scopeId,
    sequence: r.sequence,
    state: r.state,
    captureMode: r.captureMode,
    failureReason: failureCode(r.failureReason),
    requestedAtUtc: r.requestedAtUtc.toISOString(),
    startedAtUtc: iso(r.startedAtUtc),
    stoppedAtUtc: iso(r.stoppedAtUtc),
    composingSinceUtc: iso(r.composingSinceUtc),
    composedAtUtc: iso(r.composedAtUtc),
    readyAtUtc: iso(r.readyAtUtc),
    tracksPurgedAtUtc: iso(r.tracksPurgedAtUtc),
    durationSeconds: r.durationSeconds,
    composedSizeBytes: r.composedSizeBytes,
  };
}

function transcriptView(t: TranscriptOperationRow): TranscriptOperationView {
  return {
    transcriptId: t.id,
    tenantId: t.tenantId,
    scope: t.scope,
    scopeId: t.scopeId,
    recordingSessionId: t.recordingSessionId,
    state: t.state,
    failureReason: failureCode(t.failureReason),
    createdAtUtc: t.createdAtUtc.toISOString(),
    completedAtUtc: iso(t.completedAtUtc),
    durationSeconds: t.durationSeconds,
  };
}

function bytesView(b: TenantRecordingBytesRow): TenantRecordingBytesView {
  return {
    tenantId: b.tenantId,
    recordings: b.recordings,
    composedBytes: b.composedBytes,
    recordingsWithoutSize: b.recordingsWithoutSize,
  };
}

function pageView<T>(page: OperationsPageRequest, total: number, items: readonly T[]): OperationsPageView<T> {
  return { total, skip: page.skip, take: page.take, items };
}

export async function listStuckRecordings(
  input: { olderThanMinutes: number; page: OperationsPageRequest; now?: Date },
  deps: RecordingOperationsDeps,
): Promise<OperationsPageView<StuckRecordingView> & { readonly olderThanMinutes: number }> {
  const now = input.now ?? new Date();
  const cutoff = new Date(now.getTime() - input.olderThanMinutes * MINUTE_MS);
  const found = await deps.recordingOperations.listComposingBefore(cutoff, input.page);
  const items = found.items.map((r) => {
    // Mismo reloj que el barrido: la vuelta vigente, o desde que se detuvo en filas viejas.
    const since = r.composingSinceUtc ?? r.stoppedAtUtc ?? r.requestedAtUtc;
    return { ...recordingView(r), composingMinutes: Math.floor((now.getTime() - since.getTime()) / MINUTE_MS) };
  });
  return { ...pageView(input.page, found.total, items), olderThanMinutes: input.olderThanMinutes };
}

export async function listFailedRecordings(
  input: { page: OperationsPageRequest },
  deps: RecordingOperationsDeps,
): Promise<OperationsPageView<RecordingOperationView>> {
  const found = await deps.recordingOperations.listFailedRecordings(input.page);
  return pageView(input.page, found.total, found.items.map(recordingView));
}

export async function listUnpurgedTracks(
  input: { page: OperationsPageRequest; now?: Date },
  deps: RecordingOperationsDeps & {
    readonly effectiveSettings: { platform(): Promise<{ readonly recordingTracksRetentionDays?: number | null }> };
  },
): Promise<OperationsPageView<RecordingOperationView> & { readonly retentionDays: number }> {
  const now = input.now ?? new Date();
  const retentionDays = (await deps.effectiveSettings.platform()).recordingTracksRetentionDays ?? DEFAULT_TRACKS_RETENTION_DAYS;
  const found = await deps.recordingOperations.listTracksUnpurgedBefore(new Date(now.getTime() - retentionDays * DAY_MS), input.page);
  return { ...pageView(input.page, found.total, found.items.map(recordingView)), retentionDays };
}

export async function listRecordingBytesByTenant(
  input: { page: OperationsPageRequest },
  deps: RecordingOperationsDeps,
): Promise<OperationsPageView<TenantRecordingBytesView>> {
  const found = await deps.recordingOperations.recordingBytesByTenant(input.page);
  return pageView(input.page, found.total, found.items.map(bytesView));
}

export async function listFailedTranscripts(
  input: { page: OperationsPageRequest },
  deps: RecordingOperationsDeps,
): Promise<OperationsPageView<TranscriptOperationView>> {
  const found = await deps.recordingOperations.listFailedTranscripts(input.page);
  return pageView(input.page, found.total, found.items.map(transcriptView));
}

export async function transcriptQueueStatus(
  deps: RecordingOperationsDeps & { readonly transcriptQueue: TranscriptQueueProbe },
): Promise<TranscriptQueueView> {
  const [depth, backlog] = await Promise.all([
    deps.transcriptQueue.inspect().catch(() => null),
    deps.recordingOperations.transcriptBacklog(),
  ]);
  return {
    queue: depth
      ? { name: depth.queue, status: 'ok', ready: depth.ready, consumers: depth.consumers, deadLetterReady: depth.deadLetterReady }
      : { name: null, status: 'unavailable', ready: null, consumers: null, deadLetterReady: null },
    transcripts: { processing: backlog.processing, oldestProcessingSinceUtc: iso(backlog.oldestProcessingSinceUtc) },
  };
}
