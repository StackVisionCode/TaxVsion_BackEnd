import { describe, expect, it } from 'vitest';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { randomUUID } from 'node:crypto';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import type { MeetingRepository } from '../../src/application/ports/meeting-repository.js';
import type { MeetingInvitation } from '../../src/domain/meetings/meeting-invitation.js';
import type { MeetingSnapshot } from '../../src/domain/meetings/meeting.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import type { RecordingConsentEntry } from '../../src/domain/recording/recording-consent-entry.js';
import { RecordingConsentPolicy } from '../../src/domain/recording/recording-consent.js';
import type { RecordingConsentRepository } from '../../src/application/ports/recording-repository.js';
import { TenantCommunicationSettings } from '../../src/domain/settings/tenant-communication-settings.js';
import type { SettingsRepository, LimitsRepository } from '../../src/application/ports/settings-repository.js';
import type { TenantCommunicationLimitsSnapshot } from '../../src/domain/settings/tenant-communication-limits.js';
import type { IntegrationEventPublisher } from '../../src/application/ports/integration-event-publisher.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import { startMeetingRecording, startRequestedMeetingRecording } from '../../src/application/use-cases/start-meeting-recording.js';

function u(): string {
  return randomUUID();
}

class FakeMeetingRepository implements MeetingRepository {
  async listScheduledForReminder(): Promise<Meeting[]> {
    return [];
  }
  async listActiveHostedBy(): Promise<Meeting[]> {
    return [];
  }
  async countActiveHostedBy(): Promise<number> {
    return 0;
  }
  async listScheduledWithParticipant(): Promise<Meeting[]> {
    return [];
  }
  async countScheduledWithParticipant(): Promise<number> {
    return 0;
  }
  async listOpenInvitationsForInvitee(): Promise<MeetingInvitation[]> {
    return [];
  }
  private readonly store = new Map<string, Meeting>();
  async save(meeting: Meeting): Promise<void> {
    this.store.set(meeting.id, meeting);
  }
  async findById(tenantId: string, meetingId: string): Promise<Meeting | null> {
    const m = this.store.get(meetingId);
    return m && m.tenantId === tenantId ? m : null;
  }
  async findByShortCode(): Promise<Meeting | null> {
    return null;
  }
  async findByAppointmentId(): Promise<null> {
    return null;
  }
  async findByShortCodeAnyTenant(): Promise<Meeting | null> {
    return null;
  }
  async findByIdAnyTenant(): Promise<null> {
    return null;
  }
  async saveInvitation(): Promise<void> {}
  async findInvitationByHash(): Promise<MeetingInvitation | null> {
    return null;
  }
  async findInvitationById(): Promise<MeetingInvitation | null> {
    return null;
  }
  async listInvitationsByMeeting(): Promise<MeetingInvitation[]> {
    return [];
  }
  async listLive(): Promise<Meeting[]> {
    return [];
  }
  async listScheduledBefore(): Promise<Meeting[]> {
    return [];
  }
  async listUpcomingForUser(): Promise<MeetingSnapshot[]> {
    return [];
  }
  async countUpcomingForUser(): Promise<number> {
    return 0;
  }
  async listPastForUser(): Promise<MeetingSnapshot[]> {
    return [];
  }
  async countPastForUser(): Promise<number> {
    return 0;
  }
  async getStatsForUser(): Promise<{ today: number; thisWeek: number; liveNow: number; transcriptsAvailable: number }> {
    return { today: 0, thisWeek: 0, liveNow: 0, transcriptsAvailable: 0 };
  }
}

class FakeRecordingSessionRepository extends InMemoryRecordingSessionRepository {}

class FakeRecordingConsentRepository implements RecordingConsentRepository {
  private readonly rows: RecordingConsentEntry[] = [];
  async append(entry: RecordingConsentEntry): Promise<void> {
    this.rows.push(entry);
  }
  async listByScope(tenantId: string, scope: RecordingScope, scopeId: string): Promise<RecordingConsentEntry[]> {
    return this.rows.filter((row) => {
      const s = row.toSnapshot();
      return s.tenantId === tenantId && s.scope === scope && s.scopeId === scopeId;
    });
  }
}

class FakeSettingsRepository implements SettingsRepository {
  constructor(private readonly policy: RecordingConsentPolicy) {}
  async findByTenantId(tenantId: string): Promise<TenantCommunicationSettings | null> {
    const settings = TenantCommunicationSettings.defaults(tenantId);
    settings.update({ recordingConsentPolicy: this.policy });
    return settings;
  }
  async save(): Promise<void> {}
  async listTenantsWithContent(): Promise<string[]> {
    return [];
  }
}

// Requerido por el tipo LimitsRepository pero no usado en estos tests.
class FakeLimitsRepository implements LimitsRepository {
  async findByTenantId(): Promise<TenantCommunicationLimitsSnapshot | null> {
    return null;
  }
  async upsert(): Promise<void> {}
  async markSuspended(): Promise<void> {}
}
void FakeLimitsRepository;

class FakePublisher implements IntegrationEventPublisher {
  readonly events: IntegrationEvent[] = [];
  async enqueue(event: IntegrationEvent): Promise<void> {
    this.events.push(event);
  }
}

class FakeEmitter implements RealtimeEmitter {
  readonly emitted: Array<{ event: string; payload: unknown }> = [];
  emitToConversation(): void {}
  emitToCall(): void {}
  emitToMeeting(input: { event: string; envelope: { payload: unknown } }): void {
    this.emitted.push({ event: input.event, payload: input.envelope.payload });
  }
  emitToUser(): void {}
  emitToTenant(): void {}
  emitToTenantStaff(): void {}
  emitToTenantMembers(): void {}
  emitBroadcast(): void {}
}

function liveMeetingWithTwoParticipants() {
  const host = { userId: u(), displayName: 'Host' };
  const attendeeUserId = u();
  const scheduled = Meeting.schedule({ tenantId: u(), title: 'Consulta', host });
  if (!scheduled.isSuccess) throw new Error();
  const meeting = scheduled.value;
  meeting.start({ hostUserId: host.userId });
  meeting.requestJoin({ userId: attendeeUserId, displayName: 'Cliente', hasValidInvitation: false, passcodeMatch: null });
  meeting.admit({ hostUserId: host.userId, targetUserId: attendeeUserId });
  return { meeting, host, attendeeUserId };
}

function buildHarness(policy: RecordingConsentPolicy) {
  const meetings = new FakeMeetingRepository();
  const recordingSessions = new FakeRecordingSessionRepository();
  const recordingConsents = new FakeRecordingConsentRepository();
  const tenantSettings = new FakeSettingsRepository(policy);
  const publisher = new FakePublisher();
  const emitter = new FakeEmitter();
  return { meetings, recordingSessions, recordingConsents, tenantSettings, publisher, emitter };
}

async function seedRequestingSession(
  harness: ReturnType<typeof buildHarness>,
  meeting: Meeting,
  requestedByUserId: string,
) {
  await harness.meetings.save(meeting);
  const requestResult = meeting.requestRecording({ actorUserId: requestedByUserId, latestSession: null });
  if (!requestResult.isSuccess) throw new Error(requestResult.error.message);
  await harness.recordingSessions.save(requestResult.value.session);
  return requestResult.value.session;
}

describe('startMeetingRecording — policy AllAcceptedRequired', () => {
  it('does NOT start when one participant rejects', async () => {
    const harness = buildHarness(RecordingConsentPolicy.AllAcceptedRequired);
    const { meeting, host, attendeeUserId } = liveMeetingWithTwoParticipants();
    await seedRequestingSession(harness, meeting, host.userId);

    const consentResult = meeting.recordConsent({ userId: attendeeUserId, response: 'Rejected', respondedAtUtc: new Date() });
    if (!consentResult.isSuccess) throw new Error();
    await harness.recordingConsents.append(consentResult.value);

    const result = await startMeetingRecording(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('RecordingSession.ConsentPolicyNotSatisfied');

    const session = await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id);
    expect(session?.sessionState).toBe('Requesting');
    expect(harness.publisher.events).toHaveLength(0);
  });

  it('starts once every other participant explicitly accepted', async () => {
    const harness = buildHarness(RecordingConsentPolicy.AllAcceptedRequired);
    const { meeting, host, attendeeUserId } = liveMeetingWithTwoParticipants();
    await seedRequestingSession(harness, meeting, host.userId);

    const consentResult = meeting.recordConsent({ userId: attendeeUserId, response: 'Accepted', respondedAtUtc: new Date() });
    if (!consentResult.isSuccess) throw new Error();
    await harness.recordingConsents.append(consentResult.value);

    const result = await startMeetingRecording(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(true);

    const session = await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id);
    expect(session?.sessionState).toBe('Recording');
    expect(harness.publisher.events).toHaveLength(1);
    expect(harness.publisher.events[0]?.eventType).toBe('communication.meeting.recording_started.v1');
    expect(harness.emitter.emitted.some((e) => e.event === 'meeting.recording.state_changed')).toBe(true);
  });
});

describe('startRequestedMeetingRecording', () => {
  it('starts the requested recording once the person who just joined was the only answer missing', async () => {
    const harness = buildHarness(RecordingConsentPolicy.AllAcceptedRequired);
    const { meeting, host, attendeeUserId } = liveMeetingWithTwoParticipants();
    await seedRequestingSession(harness, meeting, host.userId);
    const command = { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id };

    await startRequestedMeetingRecording(command, harness);
    expect((await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id))?.sessionState).toBe('Requesting');

    const consent = meeting.recordConsent({ userId: attendeeUserId, response: 'Accepted', respondedAtUtc: new Date() });
    if (!consent.isSuccess) throw new Error();
    await harness.recordingConsents.append(consent.value);
    await startRequestedMeetingRecording(command, harness);
    expect((await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id))?.sessionState).toBe('Recording');

    await startRequestedMeetingRecording(command, harness);
    expect(harness.publisher.events).toHaveLength(1);
  });
});

describe('startMeetingRecording — policy NoRejections (default)', () => {
  // F1-05 (CG-02): el silencio ya no cuenta como aceptación, tampoco con la política heredada.
  it('does NOT start with zero explicit responses', async () => {
    const harness = buildHarness(RecordingConsentPolicy.NoRejections);
    const { meeting, host } = liveMeetingWithTwoParticipants();
    await seedRequestingSession(harness, meeting, host.userId);

    const result = await startMeetingRecording(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('RecordingSession.ConsentPolicyNotSatisfied');

    const session = await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id);
    expect(session?.sessionState).toBe('Requesting');
  });

  it('does NOT start once a participant explicitly rejects', async () => {
    const harness = buildHarness(RecordingConsentPolicy.NoRejections);
    const { meeting, host, attendeeUserId } = liveMeetingWithTwoParticipants();
    await seedRequestingSession(harness, meeting, host.userId);

    const consentResult = meeting.recordConsent({ userId: attendeeUserId, response: 'Rejected', respondedAtUtc: new Date() });
    if (!consentResult.isSuccess) throw new Error();
    await harness.recordingConsents.append(consentResult.value);

    const result = await startMeetingRecording(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(false);
  });
});

describe('recording-consent-timeout-scheduler behavior (via startMeetingRecording directly)', () => {
  // F1-05 (CG-02): al vencer la espera sin respuestas no se graba; el scheduler la marca fallida.
  it('a stale Requesting session with NoRejections and no responses stays blocked — same call the scheduler makes on timeout', async () => {
    const harness = buildHarness(RecordingConsentPolicy.NoRejections);
    const { meeting, host } = liveMeetingWithTwoParticipants();
    const session = await seedRequestingSession(harness, meeting, host.userId);

    // Simula que la sesion ya tiene mas de 30s (lo que el scheduler filtraria via listStaleRequesting).
    const stale = await harness.recordingSessions.listStaleRequesting(
      new Date(session.toSnapshot().requestedAtUtc.getTime() + 1),
      RecordingScope.Meeting,
    );
    expect(stale).toHaveLength(1);

    // El scheduler llama exactamente esto para cada sesion stale, usando el
    // requestedByUserId original como actor (ya validado Host/Cohost al pedir).
    const result = await startMeetingRecording(
      {
        tenantId: session.toSnapshot().tenantId,
        correlationId: u(),
        meetingId: session.scopeId,
        actorUserId: session.requestedByUserId,
      },
      harness,
    );
    expect(result.isSuccess).toBe(false);
    const after = await harness.recordingSessions.findLatestByScope(meeting.tenantId, RecordingScope.Meeting, meeting.id);
    expect(after?.sessionState).toBe('Requesting');
  });

  it('a stale Requesting session with AllAcceptedRequired and no responses stays blocked — scheduler must fail it, not start it', async () => {
    const harness = buildHarness(RecordingConsentPolicy.AllAcceptedRequired);
    const { meeting, host } = liveMeetingWithTwoParticipants();
    const session = await seedRequestingSession(harness, meeting, host.userId);

    const result = await startMeetingRecording(
      {
        tenantId: session.toSnapshot().tenantId,
        correlationId: u(),
        meetingId: session.scopeId,
        actorUserId: session.requestedByUserId,
      },
      harness,
    );
    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('RecordingSession.ConsentPolicyNotSatisfied');
  });
});
