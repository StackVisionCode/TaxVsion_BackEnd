/**
 * V2-F8-L04: lectura de operación cross-tenant de grabaciones y transcripts para la consola de
 * plataforma. Solo metadatos: ids, oficina, estado, fechas, duración y bytes. Nunca títulos,
 * participantes, quién pidió la grabación, manifest de pistas ni ids de archivos.
 */

export interface OperationsPageRequest {
  readonly skip: number;
  readonly take: number;
  readonly tenantId?: string | undefined;
}

export interface OperationsPage<T> {
  readonly total: number;
  readonly items: readonly T[];
}

export interface RecordingOperationRow {
  readonly id: string;
  readonly tenantId: string;
  readonly scope: string;
  readonly scopeId: string;
  readonly sequence: number;
  readonly state: string;
  readonly captureMode: string;
  readonly failureReason: string | null;
  readonly requestedAtUtc: Date;
  readonly startedAtUtc: Date | null;
  readonly stoppedAtUtc: Date | null;
  readonly composingSinceUtc: Date | null;
  readonly composedAtUtc: Date | null;
  readonly readyAtUtc: Date | null;
  readonly tracksPurgedAtUtc: Date | null;
  readonly durationSeconds: number | null;
  readonly composedSizeBytes: number | null;
}

/** Grabaciones no purgadas con archivo, por oficina. El tamaño solo se conoce del compuesto del recorder. */
export interface TenantRecordingBytesRow {
  readonly tenantId: string;
  readonly recordings: number;
  readonly composedBytes: number;
  /** Grabaciones del navegador (fallback): su tamaño vive en CloudStorage, no aquí. */
  readonly recordingsWithoutSize: number;
}

export interface TranscriptOperationRow {
  readonly id: string;
  readonly tenantId: string;
  readonly scope: string;
  readonly scopeId: string;
  readonly recordingSessionId: string | null;
  readonly state: string;
  readonly failureReason: string | null;
  readonly createdAtUtc: Date;
  readonly completedAtUtc: Date | null;
  readonly durationSeconds: number | null;
}

export interface TranscriptBacklog {
  /** Transcripts pedidos y sin terminar (en la cola o en el worker). */
  readonly processing: number;
  readonly oldestProcessingSinceUtc: Date | null;
}

export interface RecordingOperationsReader {
  /** En `Composing` desde antes del corte (filas viejas sin la columna: desde que se detuvo), las más viejas primero. */
  listComposingBefore(cutoffUtc: Date, page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>>;
  /** `Failed` sin purgar, las más recientes primero. */
  listFailedRecordings(page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>>;
  /** Captura de servidor con pistas sin purgar y compuesto anterior al corte (lo que la retención debió borrar). */
  listTracksUnpurgedBefore(composedBeforeUtc: Date, page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>>;
  /** Oficinas por bytes del compuesto, de mayor a menor. */
  recordingBytesByTenant(page: OperationsPageRequest): Promise<OperationsPage<TenantRecordingBytesRow>>;
  /** Transcripts `Failed`, los más recientes primero. */
  listFailedTranscripts(page: OperationsPageRequest): Promise<OperationsPage<TranscriptOperationRow>>;
  transcriptBacklog(): Promise<TranscriptBacklog>;
}

/** Profundidad de la cola del worker de transcripción en RabbitMQ (declaración pasiva). */
export interface TranscriptQueueDepth {
  readonly queue: string;
  /** Mensajes listos sin entregar. No cuenta los que el worker ya tomó (sin ack). */
  readonly ready: number;
  readonly consumers: number;
  /** Mensajes en la cola de errores del worker; null si no existe. */
  readonly deadLetterReady: number | null;
}

export interface TranscriptQueueProbe {
  /** null = el broker no respondió o la cola no existe. */
  inspect(): Promise<TranscriptQueueDepth | null>;
}
