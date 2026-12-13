import { afterAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope, RecordingSessionState } from '../../src/domain/recording/recording-session-state.js';
import { PrismaRecordingSessionRepository } from '../../src/infrastructure/persistence/prisma-recording-repository.js';
import { F7_SNAPSHOT_DEFAULTS } from '../helpers/fake-recording-session-repository.js';

/** Retención contra SQL Server real: las grabaciones viejas del navegador no guardaban cuándo quedaron listas. */
const prisma = new PrismaClient();
const repo = new PrismaRecordingSessionRepository(prisma);
const tenantId = randomUUID();
const DAY_MS = 86_400_000;
const daysAgo = (days: number) => new Date(Date.now() - days * DAY_MS);

function ready(requested: Date, stopped: Date | null, readyAt: Date | null): RecordingSession {
  return RecordingSession.rehydrate({
    id: randomUUID(),
    tenantId,
    scope: RecordingScope.Call,
    scopeId: randomUUID(),
    state: RecordingSessionState.Ready,
    requestedByUserId: randomUUID(),
    requestedAtUtc: requested,
    startedAtUtc: requested,
    stoppedAtUtc: stopped,
    recordingFileId: randomUUID(),
    durationSeconds: 60,
    failureReason: null,
    ...F7_SNAPSHOT_DEFAULTS,
    readyAtUtc: readyAt,
  });
}

afterAll(async () => {
  await prisma.recordingSession.deleteMany({ where: { TenantId: tenantId } });
  await prisma.$disconnect();
});

describe('PrismaRecordingSessionRepository.listReadyToPurge', () => {
  it('cuenta la edad desde el fin o la petición cuando la fila vieja no tiene fecha de lista', async () => {
    const oldReady = ready(daysAgo(40), daysAgo(40), daysAgo(40));
    const legacyStopped = ready(daysAgo(60), daysAgo(50), null);
    const legacyRequestedOnly = ready(daysAgo(70), null, null);
    const legacyFresh = ready(daysAgo(2), daysAgo(1), null);
    const readyLater = ready(daysAgo(60), daysAgo(60), daysAgo(1));
    for (const s of [oldReady, legacyStopped, legacyRequestedOnly, legacyFresh, readyLater]) await repo.save(s);

    const found = (await repo.listReadyToPurge(tenantId, daysAgo(30), 10)).map((s) => s.id);

    expect(found.sort()).toEqual([oldReady.id, legacyStopped.id, legacyRequestedOnly.id].sort());
    expect(await repo.countReadyToPurge(tenantId, daysAgo(30))).toBe(3);
  });
});
