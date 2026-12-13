import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import { runRecordingRetention } from '../../src/application/use-cases/recording-sweep.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';

/** Grabación de reunión lista hace 100 días (vence con los 90 por defecto). */
async function setup(platformPatch: Record<string, unknown>) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const recordingSessions = new InMemoryRecordingSessionRepository();
  const requestDeletion = vi.fn(async () => undefined);
  const host = { userId: randomUUID(), displayName: 'Host' };
  const meeting = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!meeting.isSuccess) throw new Error(meeting.error.message);
  runtime.repository.meetings.set(meeting.value.id, meeting.value);
  const session = RecordingSession.request({
    tenantId,
    scope: RecordingScope.Meeting,
    scopeId: meeting.value.id,
    requestedByUserId: host.userId,
  });
  if (!session.isSuccess) throw new Error(session.error.message);
  const readyAt = new Date(Date.now() - 100 * 86_400_000);
  session.value.start({ policyAllows: true, now: new Date(readyAt.getTime() - 600_000) });
  session.value.stop(readyAt);
  session.value.beginProcessing(randomUUID());
  session.value.markReady({ now: readyAt });
  await recordingSessions.save(session.value);
  const deps = {
    ...runtime.deps,
    effectiveSettings: new FakeEffectiveSettingsResolver(platformPatch as never),
    recordingSessions,
    calls: { findById: async () => null } as unknown as CallRepository,
    settings: { listTenantsWithContent: async () => [tenantId] },
    fileDeletion: { requestDeletion },
  };
  return { deps, requestDeletion, recordingSessions, sessionId: session.value.id, tenantId };
}

// CP-02 (D-11): la purga de grabaciones primero corre en simulación: cuenta y no borra.
describe('runRecordingRetention (CP-02)', () => {
  it('by default it simulates: counts the expired recording and deletes nothing', async () => {
    const { deps, requestDeletion, recordingSessions, tenantId, sessionId } = await setup({});

    const report = await runRecordingRetention(
      new Date(),
      deps as Parameters<typeof runRecordingRetention>[1],
    );

    expect(report).toMatchObject({ recordings: 0, dryRunRecordings: 1 });
    expect(requestDeletion).not.toHaveBeenCalled();
    const [left] = await recordingSessions.listReadyToPurge(tenantId, new Date(), 10);
    expect(left?.id).toBe(sessionId);
  });

  it('in real mode it deletes the expired recording', async () => {
    const { deps, requestDeletion } = await setup({ purgeDryRun: false });

    const report = await runRecordingRetention(
      new Date(),
      deps as Parameters<typeof runRecordingRetention>[1],
    );

    expect(report.recordings).toBe(1);
    expect(requestDeletion).toHaveBeenCalledTimes(1);
  });
});
