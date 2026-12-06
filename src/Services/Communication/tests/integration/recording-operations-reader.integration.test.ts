import { afterAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { PrismaRecordingOperationsReader } from '../../src/infrastructure/persistence/prisma-recording-operations-reader.js';

/** V2-F8-L04 contra SQL Server real: filtros, orden, paginación y bytes por oficina. Solo filas propias de la prueba. */
const prisma = new PrismaClient();
const reader = new PrismaRecordingOperationsReader(prisma);
const tenantA = randomUUID();
const tenantB = randomUUID();
const HOUR_MS = 3_600_000;
const DAY_MS = 86_400_000;

async function session(
  tenantId: string,
  data: {
    state: string;
    captureMode?: string;
    composingAgoMs?: number | null;
    stoppedAgoMs?: number;
    composedAgoMs?: number | null;
    composedSizeBytes?: bigint | null;
    composedFileId?: string | null;
    recordingFileId?: string | null;
    tracksManifestJson?: string | null;
    failureReason?: string | null;
    purged?: boolean;
  },
): Promise<string> {
  const now = Date.now();
  const id = randomUUID();
  await prisma.recordingSession.create({
    data: {
      Id: id,
      TenantId: tenantId,
      Scope: 'Meeting',
      ScopeId: randomUUID(),
      Sequence: 1,
      State: data.state,
      RequestedByUserId: randomUUID(),
      RequestedAtUtc: new Date(now - 10 * HOUR_MS),
      StartedAtUtc: new Date(now - 10 * HOUR_MS),
      StoppedAtUtc: new Date(now - (data.stoppedAgoMs ?? 5 * HOUR_MS)),
      CaptureMode: data.captureMode ?? 'Server',
      ComposingSinceUtc: data.composingAgoMs === null || data.composingAgoMs === undefined ? null : new Date(now - data.composingAgoMs),
      ComposedAtUtc: data.composedAgoMs === null || data.composedAgoMs === undefined ? null : new Date(now - data.composedAgoMs),
      ComposedSizeBytes: data.composedSizeBytes ?? null,
      ComposedFileId: data.composedFileId ?? null,
      RecordingFileId: data.recordingFileId ?? null,
      TracksManifestJson: data.tracksManifestJson ?? null,
      FailureReason: data.failureReason ?? null,
      PurgedAtUtc: data.purged ? new Date() : null,
    },
  });
  return id;
}

afterAll(async () => {
  await prisma.recordingSession.deleteMany({ where: { TenantId: { in: [tenantA, tenantB] } } });
  await prisma.transcriptArtifact.deleteMany({ where: { TenantId: { in: [tenantA, tenantB] } } });
  await prisma.$disconnect();
});

describe('PrismaRecordingOperationsReader (SQL Server)', () => {
  it('lists stuck, failed and unpurged recordings with paging and tenant filter', async () => {
    const overdue = await session(tenantA, { state: 'Composing', composingAgoMs: 3 * HOUR_MS });
    const legacy = await session(tenantA, { state: 'Composing', composingAgoMs: null, stoppedAgoMs: 2 * HOUR_MS });
    await session(tenantA, { state: 'Composing', composingAgoMs: 60_000 });
    const failed = await session(tenantA, { state: 'Failed', failureReason: 'CompositionTimeout' });
    await session(tenantA, { state: 'Failed', purged: true });
    const tracks = await session(tenantA, { state: 'Ready', composedAgoMs: 10 * DAY_MS, tracksManifestJson: '{"tracks":[]}' });
    await session(tenantA, { state: 'Ready', composedAgoMs: DAY_MS, tracksManifestJson: '{"tracks":[]}' });

    const cutoff = new Date(Date.now() - HOUR_MS);
    const stuck = await reader.listComposingBefore(cutoff, { skip: 0, take: 100, tenantId: tenantA });
    expect(stuck.total).toBe(2);
    expect(stuck.items.map((r) => r.id).sort()).toEqual([overdue, legacy].sort());

    const firstPage = await reader.listComposingBefore(cutoff, { skip: 0, take: 1, tenantId: tenantA });
    expect(firstPage).toMatchObject({ total: 2 });
    expect(firstPage.items).toHaveLength(1);

    const failedPage = await reader.listFailedRecordings({ skip: 0, take: 100, tenantId: tenantA });
    expect(failedPage.items.map((r) => r.id)).toEqual([failed]);
    expect(failedPage.items[0]?.failureReason).toBe('CompositionTimeout');

    const unpurged = await reader.listTracksUnpurgedBefore(new Date(Date.now() - 7 * DAY_MS), { skip: 0, take: 100, tenantId: tenantA });
    expect(unpurged.items.map((r) => r.id)).toEqual([tracks]);
  });

  it('sums composed bytes per office and counts recordings without size', async () => {
    await session(tenantB, { state: 'Ready', composedFileId: randomUUID(), composedSizeBytes: 3_000_000_000n });
    await session(tenantB, { state: 'Ready', composedFileId: randomUUID(), composedSizeBytes: 2_000_000_000n });
    await session(tenantB, { state: 'Ready', captureMode: 'Client', recordingFileId: randomUUID() });
    await session(tenantB, { state: 'Failed' });

    const bytes = await reader.recordingBytesByTenant({ skip: 0, take: 100, tenantId: tenantB });

    expect(bytes).toEqual({ total: 1, items: [{ tenantId: tenantB, recordings: 3, composedBytes: 5_000_000_000, recordingsWithoutSize: 1 }] });
  });

  it('lists failed transcripts and the processing backlog', async () => {
    const failedId = randomUUID();
    await prisma.transcriptArtifact.create({
      data: { Id: failedId, TenantId: tenantA, Scope: 'Meeting', ScopeId: randomUUID(), State: 'Failed', FailureReason: 'WhisperTimeout' },
    });
    await prisma.transcriptArtifact.create({
      data: { Id: randomUUID(), TenantId: tenantA, Scope: 'Call', ScopeId: randomUUID(), State: 'Processing' },
    });

    const failed = await reader.listFailedTranscripts({ skip: 0, take: 100, tenantId: tenantA });
    expect(failed.items.map((t) => [t.id, t.failureReason])).toEqual([[failedId, 'WhisperTimeout']]);

    const backlog = await reader.transcriptBacklog();
    expect(backlog.processing).toBeGreaterThanOrEqual(1);
    expect(backlog.oldestProcessingSinceUtc).not.toBeNull();
  });
});
