import type { Prisma, PrismaClient } from '@prisma/client';
import type {
  OperationsPage,
  OperationsPageRequest,
  RecordingOperationRow,
  RecordingOperationsReader,
  TenantRecordingBytesRow,
  TranscriptBacklog,
  TranscriptOperationRow,
} from '../../application/ports/recording-operations-reader.js';

// Solo columnas de metadatos: sin quién pidió, manifest de pistas ni ids de archivos.
const RECORDING_SELECT = {
  Id: true,
  TenantId: true,
  Scope: true,
  ScopeId: true,
  Sequence: true,
  State: true,
  CaptureMode: true,
  FailureReason: true,
  RequestedAtUtc: true,
  StartedAtUtc: true,
  StoppedAtUtc: true,
  ComposingSinceUtc: true,
  ComposedAtUtc: true,
  ReadyAtUtc: true,
  TracksPurgedAtUtc: true,
  DurationSeconds: true,
  ComposedSizeBytes: true,
} satisfies Prisma.RecordingSessionSelect;

const TRANSCRIPT_SELECT = {
  Id: true,
  TenantId: true,
  Scope: true,
  ScopeId: true,
  RecordingSessionId: true,
  State: true,
  FailureReason: true,
  CreatedAtUtc: true,
  CompletedAtUtc: true,
  DurationSeconds: true,
} satisfies Prisma.TranscriptArtifactSelect;

type RecordingSelected = Prisma.RecordingSessionGetPayload<{ select: typeof RECORDING_SELECT }>;
type TranscriptSelected = Prisma.TranscriptArtifactGetPayload<{ select: typeof TRANSCRIPT_SELECT }>;

function toRecordingRow(r: RecordingSelected): RecordingOperationRow {
  return {
    id: r.Id,
    tenantId: r.TenantId,
    scope: r.Scope,
    scopeId: r.ScopeId,
    sequence: r.Sequence,
    state: r.State,
    captureMode: r.CaptureMode,
    failureReason: r.FailureReason,
    requestedAtUtc: r.RequestedAtUtc,
    startedAtUtc: r.StartedAtUtc,
    stoppedAtUtc: r.StoppedAtUtc,
    composingSinceUtc: r.ComposingSinceUtc,
    composedAtUtc: r.ComposedAtUtc,
    readyAtUtc: r.ReadyAtUtc,
    tracksPurgedAtUtc: r.TracksPurgedAtUtc,
    durationSeconds: r.DurationSeconds,
    composedSizeBytes: r.ComposedSizeBytes === null ? null : Number(r.ComposedSizeBytes),
  };
}

function toTranscriptRow(t: TranscriptSelected): TranscriptOperationRow {
  return {
    id: t.Id,
    tenantId: t.TenantId,
    scope: t.Scope,
    scopeId: t.ScopeId,
    recordingSessionId: t.RecordingSessionId,
    state: t.State,
    failureReason: t.FailureReason,
    createdAtUtc: t.CreatedAtUtc,
    completedAtUtc: t.CompletedAtUtc,
    durationSeconds: t.DurationSeconds,
  };
}

const tenantFilter = (page: OperationsPageRequest) => (page.tenantId ? { TenantId: page.tenantId } : {});

/** V2-F8-L04: lectura cross-tenant de operación (CQRS); nunca toca títulos, participantes ni contenido. */
export class PrismaRecordingOperationsReader implements RecordingOperationsReader {
  constructor(private readonly prisma: PrismaClient) {}

  private async recordings(
    where: Prisma.RecordingSessionWhereInput,
    orderBy: Prisma.RecordingSessionOrderByWithRelationInput[],
    page: OperationsPageRequest,
  ): Promise<OperationsPage<RecordingOperationRow>> {
    const [total, rows] = await Promise.all([
      this.prisma.recordingSession.count({ where }),
      this.prisma.recordingSession.findMany({ where, select: RECORDING_SELECT, orderBy, skip: page.skip, take: page.take }),
    ]);
    return { total, items: rows.map(toRecordingRow) };
  }

  listComposingBefore(cutoffUtc: Date, page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>> {
    // Mismo criterio que el barrido (listComposingSince).
    return this.recordings(
      {
        ...tenantFilter(page),
        State: 'Composing',
        OR: [{ ComposingSinceUtc: { lt: cutoffUtc } }, { ComposingSinceUtc: null, StoppedAtUtc: { lt: cutoffUtc } }],
      },
      [{ ComposingSinceUtc: 'asc' }, { StoppedAtUtc: 'asc' }, { Id: 'asc' }],
      page,
    );
  }

  listFailedRecordings(page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>> {
    return this.recordings(
      { ...tenantFilter(page), State: 'Failed', PurgedAtUtc: null },
      [{ RequestedAtUtc: 'desc' }, { Id: 'asc' }],
      page,
    );
  }

  listTracksUnpurgedBefore(composedBeforeUtc: Date, page: OperationsPageRequest): Promise<OperationsPage<RecordingOperationRow>> {
    // Mismo criterio que la retención (listTracksToPurge).
    return this.recordings(
      {
        ...tenantFilter(page),
        CaptureMode: 'Server',
        // El video aún puede estar esperando espacio: la transcripción necesitará las pistas.
        State: { not: 'Processing' },
        TracksPurgedAtUtc: null,
        TracksManifestJson: { not: null },
        ComposedAtUtc: { lt: composedBeforeUtc },
      },
      [{ ComposedAtUtc: 'asc' }, { Id: 'asc' }],
      page,
    );
  }

  async recordingBytesByTenant(page: OperationsPageRequest): Promise<OperationsPage<TenantRecordingBytesRow>> {
    // Grabaciones no purgadas que tienen archivo (compuesto del recorder o archivo del navegador).
    const where: Prisma.RecordingSessionWhereInput = {
      ...tenantFilter(page),
      PurgedAtUtc: null,
      OR: [{ ComposedFileId: { not: null } }, { RecordingFileId: { not: null } }],
    };
    const [tenants, groups] = await Promise.all([
      this.prisma.recordingSession.groupBy({ by: ['TenantId'], where }),
      this.prisma.recordingSession.groupBy({
        by: ['TenantId'],
        where,
        _count: { _all: true, ComposedSizeBytes: true },
        _sum: { ComposedSizeBytes: true },
        orderBy: [{ _sum: { ComposedSizeBytes: 'desc' } }, { TenantId: 'asc' }],
        skip: page.skip,
        take: page.take,
      }),
    ]);
    return {
      total: tenants.length,
      items: groups.map((g) => ({
        tenantId: g.TenantId,
        recordings: g._count._all,
        composedBytes: Number(g._sum.ComposedSizeBytes ?? 0n),
        recordingsWithoutSize: g._count._all - g._count.ComposedSizeBytes,
      })),
    };
  }

  async listFailedTranscripts(page: OperationsPageRequest): Promise<OperationsPage<TranscriptOperationRow>> {
    const where: Prisma.TranscriptArtifactWhereInput = { ...tenantFilter(page), State: 'Failed' };
    const [total, rows] = await Promise.all([
      this.prisma.transcriptArtifact.count({ where }),
      this.prisma.transcriptArtifact.findMany({
        where,
        select: TRANSCRIPT_SELECT,
        orderBy: [{ CreatedAtUtc: 'desc' }, { Id: 'asc' }],
        skip: page.skip,
        take: page.take,
      }),
    ]);
    return { total, items: rows.map(toTranscriptRow) };
  }

  async transcriptBacklog(): Promise<TranscriptBacklog> {
    const result = await this.prisma.transcriptArtifact.aggregate({
      where: { State: 'Processing' },
      _count: { _all: true },
      _min: { CreatedAtUtc: true },
    });
    return { processing: result._count._all, oldestProcessingSinceUtc: result._min.CreatedAtUtc };
  }
}
