import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import type { RecordingSession } from '../../src/domain/recording/recording-session.js';
import type { OfficeStorageSpace, StorageSpaceReader } from '../../src/application/ports/storage-space-reader.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type {
  IdempotencyReservation,
  IdempotencyStore,
} from '../../src/application/ports/idempotency-store.js';
import { requestMeetingRecording } from '../../src/application/use-cases/request-meeting-recording.js';
import { afterRecordingStopped, failRecording } from '../../src/application/use-cases/recording-lifecycle.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

const key = 'communication.recording_minutes_per_period';

const idempotency: IdempotencyStore = {
  async tryReserve<T>(): Promise<IdempotencyReservation<T>> {
    return { status: 'fresh', token: randomUUID() };
  },
  async commit(): Promise<void> {},
  async release(): Promise<void> {},
};

async function setup(extraMinutes: number) {
  const runtime = buildMeetingRuntime();
  const effectiveSettings = new FakeEffectiveSettingsResolver({ serverSideRecordingEnabled: false });
  const tenantId = randomUUID();
  const cap = (await effectiveSettings.resolve(tenantId)).recording.maxMinutesMeeting;
  const built = buildQuotas({ limits: { recordingMinutesPerPeriod: cap + extraMinutes } });
  const recordingSessions = new InMemoryRecordingSessionRepository();
  const deps = {
    ...runtime.deps,
    effectiveSettings,
    recordingSessions,
    idempotency,
    calls: {} as CallRepository,
    quotas: built.quotas,
  };
  return { runtime, tenantId, cap, recordingSessions, deps, ...built };
}

function liveMeeting(runtime: ReturnType<typeof buildMeetingRuntime>, tenantId: string) {
  const host = { userId: randomUUID(), displayName: 'Host' };
  const scheduled = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!scheduled.isSuccess) throw new Error(scheduled.error.message);
  scheduled.value.start({ hostUserId: host.userId, maxDurationMinutes: 60 });
  runtime.repository.meetings.set(scheduled.value.id, scheduled.value);
  return { meetingId: scheduled.value.id, hostUserId: host.userId };
}

function request(
  deps: Awaited<ReturnType<typeof setup>>['deps'] & { storageSpace?: StorageSpaceReader },
  tenantId: string,
  meeting: { meetingId: string; hostUserId: string },
) {
  return requestMeetingRecording(
    {
      tenantId,
      correlationId: randomUUID(),
      clientKey: randomUUID(),
      meetingId: meeting.meetingId,
      actorUserId: meeting.hostUserId,
    },
    deps as Parameters<typeof requestMeetingRecording>[1],
  );
}

describe('recording minutes quota (communication.recording_minutes_per_period)', () => {
  it('without minutes for one more recording it does not start; a recording in progress ends and keeps its real minutes', async () => {
    const { runtime, tenantId, cap, recordingSessions, deps, ledger, quotas } = await setup(30);
    const first = liveMeeting(runtime, tenantId);
    const second = liveMeeting(runtime, tenantId);

    expect((await request(deps, tenantId, first)).isSuccess).toBe(true);
    const period = (await quotas.currentPeriod(tenantId)).key;
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(cap);

    const denied = await request(deps, tenantId, second);
    expect(!denied.isSuccess && denied.error).toMatchObject({
      code: 'Communication.Quota.RecordingMinutesExceeded',
      params: { key, limit: cap + 30, used: cap },
    });
    expect(!denied.isSuccess && typeof denied.error.params?.['resetsAtUtc']).toBe('string');
    expect(
      await recordingSessions.findLatestByScope(tenantId, RecordingScope.Meeting, second.meetingId),
    ).toBeNull();

    // La grabación en curso no se corta: al cerrarla se confirman los minutos reales.
    const session = await sessionOf(recordingSessions, tenantId, first.meetingId);
    const now = Date.now();
    session.start({ policyAllows: true, now: new Date(now - 10 * 60_000) });
    session.stop(new Date(now));
    await recordingSessions.save(session);
    await afterRecordingStopped(session, deps as Parameters<typeof afterRecordingStopped>[1], randomUUID());

    expect(await ledger.getUsage(tenantId, key, period)).toMatchObject({ used: 10, reserved: 0 });
    expect((await request(deps, tenantId, second)).isSuccess).toBe(true);
  });

  it('a failed recording gives its minutes back', async () => {
    const { runtime, tenantId, recordingSessions, deps, ledger, quotas } = await setup(30);
    const meeting = liveMeeting(runtime, tenantId);
    await request(deps, tenantId, meeting);

    const session = await sessionOf(recordingSessions, tenantId, meeting.meetingId);
    await failRecording(
      session,
      'RecorderUnavailable',
      deps as Parameters<typeof failRecording>[2],
      randomUUID(),
    );

    const period = (await quotas.currentPeriod(tenantId)).key;
    expect(await ledger.getUsage(tenantId, key, period)).toMatchObject({ used: 0, reserved: 0 });
  });
});

async function sessionOf(
  sessions: InMemoryRecordingSessionRepository,
  tenantId: string,
  meetingId: string,
): Promise<RecordingSession> {
  const session = await sessions.findLatestByScope(tenantId, RecordingScope.Meeting, meetingId);
  if (!session) throw new Error('recording session not saved');
  return session;
}

describe('office storage before recording', () => {
  const withSpace = async (space: OfficeStorageSpace | null) => {
    const built = await setup(30);
    const meeting = liveMeeting(built.runtime, built.tenantId);
    const result = await request({ ...built.deps, storageSpace: { read: async () => space } }, built.tenantId, meeting);
    return { ...built, meeting, result };
  };

  it('with the storage full nobody is asked for consent and no minutes are taken', async () => {
    const { result, recordingSessions, tenantId, meeting, ledger, quotas } = await withSpace({ availableBytes: 1024, isSuspended: false });

    expect(!result.isSuccess && result.error.code).toBe('StorageQuota.Exceeded');
    expect(await recordingSessions.findLatestByScope(tenantId, RecordingScope.Meeting, meeting.meetingId)).toBeNull();
    const period = (await quotas.currentPeriod(tenantId)).key;
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(0);
  });

  it('a suspended office gets its own code', async () => {
    const { result } = await withSpace({ availableBytes: 10 ** 12, isSuspended: true });
    expect(!result.isSuccess && result.error.code).toBe('StorageQuota.Suspended');
  });

  it('with little space it records and says how many minutes fit', async () => {
    const { result } = await withSpace({ availableBytes: 130_000_000, isSuspended: false });
    expect(result.isSuccess && result.value.storageMinutesLeft).toBe(10);
  });

  it.each([null, { availableBytes: 10 ** 12, isSuspended: false }])('with room, or without an answer, it records without a warning', async (space) => {
    const { result } = await withSpace(space);
    expect(result.isSuccess).toBe(true);
    expect(result.isSuccess && 'storageMinutesLeft' in result.value).toBe(false);
  });
});
