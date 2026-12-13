import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { Call } from '../../src/domain/calls/call.js';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import { PlatformCommunicationSettings } from '../../src/domain/settings/platform-communication-settings.js';
import { TenantCommunicationSettings } from '../../src/domain/settings/tenant-communication-settings.js';
import { resolveEffectiveSettings } from '../../src/domain/settings/effective-communication-settings.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type {
  IdempotencyReservation,
  IdempotencyStore,
} from '../../src/application/ports/idempotency-store.js';
import { requestTranscript } from '../../src/application/use-cases/recording-lifecycle.js';
import { requestMeetingRecording } from '../../src/application/use-cases/request-meeting-recording.js';
import { requestCallRecording } from '../../src/application/use-cases/request-call-recording.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';

const PROCESSING_STARTED = 'communication.meeting.recording_processing_started.v1';
const CALL_PROCESSING_STARTED = 'communication.call.recording_processing_started.v1';

/** Resolver con la oficina ajustada (sin plan: el transcript está incluido). */
function resolverWith(officePatch: Record<string, unknown>) {
  return {
    resolve: async (tenantId: string) => {
      const office = TenantCommunicationSettings.defaults(tenantId);
      const updated = office.update(officePatch as never);
      if (!updated.isSuccess) throw new Error(updated.error.message);
      return resolveEffectiveSettings({
        platform: {
          ...PlatformCommunicationSettings.defaults().toSnapshot(),
          serverSideRecordingEnabled: false,
        },
        limits: null,
        constraints: null,
        tenant: office.toSnapshot(),
      });
    },
  };
}

const idempotency: IdempotencyStore = {
  async tryReserve<T>(): Promise<IdempotencyReservation<T>> {
    return { status: 'fresh', token: randomUUID() };
  },
  async commit(): Promise<void> {},
  async release(): Promise<void> {},
};

function liveMeeting(runtime: ReturnType<typeof buildMeetingRuntime>, tenantId: string) {
  const host = { userId: randomUUID(), displayName: 'Host' };
  const meeting = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!meeting.isSuccess) throw new Error(meeting.error.message);
  meeting.value.start({ hostUserId: host.userId, maxDurationMinutes: 60 });
  runtime.repository.meetings.set(meeting.value.id, meeting.value);
  return { meetingId: meeting.value.id, hostUserId: host.userId };
}

/** Grabación de reunión de 10 min ya subida, lista para pedir el transcript. */
async function finishedRecording(officePatch: Record<string, unknown>) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const recordingSessions = new InMemoryRecordingSessionRepository();
  const deps = {
    ...runtime.deps,
    effectiveSettings: resolverWith(officePatch),
    recordingSessions,
    calls: { findById: async () => null } as unknown as CallRepository,
  };
  const { meetingId, hostUserId } = liveMeeting(runtime, tenantId);
  const session = RecordingSession.request({
    tenantId,
    scope: RecordingScope.Meeting,
    scopeId: meetingId,
    requestedByUserId: hostUserId,
  });
  if (!session.isSuccess) throw new Error(session.error.message);
  const now = Date.now();
  session.value.start({ policyAllows: true, now: new Date(now - 10 * 60_000) });
  session.value.stop(new Date(now));
  session.value.beginProcessing(randomUUID());
  await recordingSessions.save(session.value);
  return { runtime, deps, session: session.value };
}

async function consentRequest(officePatch: Record<string, unknown>) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const meeting = liveMeeting(runtime, tenantId);
  const result = await requestMeetingRecording(
    {
      tenantId,
      correlationId: randomUUID(),
      clientKey: randomUUID(),
      meetingId: meeting.meetingId,
      actorUserId: meeting.hostUserId,
    },
    {
      ...runtime.deps,
      effectiveSettings: resolverWith(officePatch),
      recordingSessions: new InMemoryRecordingSessionRepository(),
      idempotency,
    } as Parameters<typeof requestMeetingRecording>[1],
  );
  if (!result.isSuccess) throw new Error(result.error.message);
  return runtime.emitter.emitted.find((e) => e.event === 'meeting.recording.consent_requested')?.payload as
    | { transcriptEnabled?: boolean }
    | undefined;
}

// CG-03 (D-76): la oficina decide si las grabaciones de reunión se transcriben; encendido por defecto.
describe('TenantCommunicationSettings — meeting transcript (CG-03)', () => {
  it('a new office transcribes meeting recordings', async () => {
    const tenantId = randomUUID();
    expect(TenantCommunicationSettings.defaults(tenantId).toSnapshot().meetingTranscriptEnabled).toBe(true);
    expect((await resolverWith({}).resolve(tenantId)).recording.meetingTranscriptEnabled).toBe(true);
  });

  it('with the switch on, the finished recording asks for its transcript', async () => {
    const { runtime, deps, session } = await finishedRecording({});
    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect(runtime.publisher.types()).toContain(PROCESSING_STARTED);
  });

  it('with the switch off, the finished recording is not transcribed', async () => {
    const { runtime, deps, session } = await finishedRecording({ meetingTranscriptEnabled: false });
    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect(runtime.publisher.types()).not.toContain(PROCESSING_STARTED);
  });

  it('the recording notice tells participants whether there will be a transcript', async () => {
    expect((await consentRequest({}))?.transcriptEnabled).toBe(true);
    expect((await consentRequest({ meetingTranscriptEnabled: false }))?.transcriptEnabled).toBe(false);
  });
});

/** Llamada activa entre dos personas, guardada en un repositorio en memoria. */
function activeCall(tenantId: string) {
  const caller = { userId: randomUUID(), displayName: 'Caller' };
  const callee = { userId: randomUUID(), displayName: 'Callee' };
  const initiated = Call.initiate({ tenantId, kind: 'Audio', caller, callee });
  if (!initiated.isSuccess) throw new Error(initiated.error.message);
  const call = initiated.value;
  call.accept({ byUserId: callee.userId, calleeDisplayName: callee.displayName });
  call.markActive();
  const calls = {
    findById: async (t: string, id: string) => (t === tenantId && id === call.id ? call : null),
    save: async () => {},
  } as unknown as CallRepository;
  return { call, caller, calls };
}

/** Grabación de llamada de 10 min ya subida, lista para pedir el transcript. */
async function finishedCallRecording(officePatch: Record<string, unknown>) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const recordingSessions = new InMemoryRecordingSessionRepository();
  const { call, caller, calls } = activeCall(tenantId);
  const deps = { ...runtime.deps, effectiveSettings: resolverWith(officePatch), recordingSessions, calls };
  const session = RecordingSession.request({
    tenantId,
    scope: RecordingScope.Call,
    scopeId: call.id,
    requestedByUserId: caller.userId,
  });
  if (!session.isSuccess) throw new Error(session.error.message);
  const now = Date.now();
  session.value.start({ policyAllows: true, now: new Date(now - 10 * 60_000) });
  session.value.stop(new Date(now));
  session.value.beginProcessing(randomUUID());
  await recordingSessions.save(session.value);
  return { runtime, deps, session: session.value };
}

async function callConsentRequest(officePatch: Record<string, unknown>) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const { call, caller, calls } = activeCall(tenantId);
  const result = await requestCallRecording(
    {
      tenantId,
      correlationId: randomUUID(),
      clientKey: randomUUID(),
      callId: call.id,
      actorUserId: caller.userId,
    },
    {
      effectiveSettings: resolverWith(officePatch),
      calls,
      recordingSessions: new InMemoryRecordingSessionRepository(),
      idempotency,
      publisher: runtime.publisher,
      emitter: runtime.emitter,
    } as Parameters<typeof requestCallRecording>[1],
  );
  if (!result.isSuccess) throw new Error(result.error.message);
  return runtime.emitter.emitted.find((e) => e.event === 'call.recording.consent_requested')?.payload as
    | { transcriptEnabled?: boolean }
    | undefined;
}

// D-81: el mismo interruptor de la oficina cubre las grabaciones de llamadas.
describe('TenantCommunicationSettings — call transcript (D-81)', () => {
  it('with the switch on, the finished call recording asks for its transcript', async () => {
    const { runtime, deps, session } = await finishedCallRecording({});
    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect(runtime.publisher.types()).toContain(CALL_PROCESSING_STARTED);
  });

  it('with the switch off, the finished call recording is not transcribed', async () => {
    const { runtime, deps, session } = await finishedCallRecording({ meetingTranscriptEnabled: false });
    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect(runtime.publisher.types()).not.toContain(CALL_PROCESSING_STARTED);
  });

  it('the call recording notice tells participants whether there will be a transcript', async () => {
    expect((await callConsentRequest({}))?.transcriptEnabled).toBe(true);
    expect((await callConsentRequest({ meetingTranscriptEnabled: false }))?.transcriptEnabled).toBe(false);
  });
});
