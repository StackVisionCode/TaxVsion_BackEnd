import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import { requestTranscript } from '../../src/application/use-cases/recording-lifecycle.js';
import { bindTranscriptConsumers } from '../../src/application/event-handlers/transcript-consumers.js';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';
import { buildQuotas } from '../helpers/fake-communication-quotas.js';

const key = 'communication.transcript_minutes_per_period';

async function setup(limit: number) {
  const runtime = buildMeetingRuntime();
  const tenantId = randomUUID();
  const built = buildQuotas({ limits: { transcriptMinutesPerPeriod: limit } });
  const recordingSessions = new InMemoryRecordingSessionRepository();
  const deps = {
    ...runtime.deps,
    effectiveSettings: new FakeEffectiveSettingsResolver({ serverSideRecordingEnabled: false }),
    recordingSessions,
    calls: { findById: async () => null } as unknown as CallRepository,
    quotas: built.quotas,
  };

  // Reunión en vivo con una grabación de 10 minutos ya subida.
  const host = { userId: randomUUID(), displayName: 'Host' };
  const meeting = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!meeting.isSuccess) throw new Error(meeting.error.message);
  meeting.value.start({ hostUserId: host.userId, maxDurationMinutes: 60 });
  runtime.repository.meetings.set(meeting.value.id, meeting.value);
  const session = RecordingSession.request({
    tenantId,
    scope: RecordingScope.Meeting,
    scopeId: meeting.value.id,
    requestedByUserId: host.userId,
  });
  if (!session.isSuccess) throw new Error(session.error.message);
  const now = Date.now();
  session.value.start({ policyAllows: true, now: new Date(now - 10 * 60_000) });
  session.value.stop(new Date(now));
  session.value.beginProcessing(randomUUID());
  await recordingSessions.save(session.value);

  return { runtime, tenantId, deps, session: session.value, meetingId: meeting.value.id, ...built };
}

describe('transcript minutes quota (communication.transcript_minutes_per_period)', () => {
  it('without minutes the transcript is not queued', async () => {
    const { runtime, deps, session } = await setup(5);

    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());

    expect(runtime.publisher.types()).not.toContain('communication.meeting.recording_processing_started.v1');
  });

  it('queuing reserves the known minutes; the ready transcript keeps them and a failed one gives them back', async () => {
    const { runtime, tenantId, deps, session, meetingId, ledger, quotas } = await setup(30);
    const period = (await quotas.currentPeriod(tenantId)).key;

    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect(runtime.publisher.types()).toContain('communication.meeting.recording_processing_started.v1');
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(10);

    // Reintento del mismo trabajo: no reserva otra vez.
    await requestTranscript(session, deps as Parameters<typeof requestTranscript>[1], randomUUID());
    expect((await ledger.getUsage(tenantId, key, period)).reserved).toBe(10);

    const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    bindTranscriptConsumers(
      (type, handler) => handlers.set(type, handler),
      deps as Parameters<typeof bindTranscriptConsumers>[1],
    );
    const recordingFileId = session.toSnapshot().recordingFileId ?? '';
    await handlerOf(
      handlers,
      'communication.meeting.transcript_ready.v1',
    )(envelope(tenantId, { meetingId, transcriptFileId: randomUUID(), recordingFileId }));

    expect(await ledger.getUsage(tenantId, key, period)).toMatchObject({ used: 10, reserved: 0 });

    // Un fallo posterior del mismo trabajo no devuelve lo ya transcrito; uno sin confirmar sí libera.
    const other = await setup(30);
    await requestTranscript(
      other.session,
      other.deps as Parameters<typeof requestTranscript>[1],
      randomUUID(),
    );
    const otherHandlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    bindTranscriptConsumers(
      (type, handler) => otherHandlers.set(type, handler),
      other.deps as Parameters<typeof bindTranscriptConsumers>[1],
    );
    await handlerOf(
      otherHandlers,
      'communication.meeting.transcript_failed.v1',
    )(
      envelope(other.tenantId, {
        meetingId: other.meetingId,
        recordingFileId: other.session.toSnapshot().recordingFileId ?? '',
      }),
    );
    const otherPeriod = (await other.quotas.currentPeriod(other.tenantId)).key;
    expect(await other.ledger.getUsage(other.tenantId, key, otherPeriod)).toMatchObject({
      used: 0,
      reserved: 0,
    });
  });
});

function envelope(tenantId: string, payload: Record<string, unknown>): IncomingEnvelope {
  return {
    eventId: randomUUID(),
    eventType: 'test',
    tenantId,
    occurredOnUtc: new Date().toISOString(),
    payload,
  };
}

function handlerOf(
  handlers: Map<string, (env: IncomingEnvelope) => Promise<void>>,
  type: string,
): (env: IncomingEnvelope) => Promise<void> {
  const handler = handlers.get(type);
  if (!handler) throw new Error(`no handler for ${type}`);
  return handler;
}
