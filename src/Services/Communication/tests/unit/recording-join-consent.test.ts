import { describe, expect, it, vi } from 'vitest';
import { randomUUID } from 'node:crypto';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import { RecordingConsentEntry } from '../../src/domain/recording/recording-consent-entry.js';
import type { RecordingConsentRepository } from '../../src/application/ports/recording-repository.js';
import type { MeetingRepository } from '../../src/application/ports/meeting-repository.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import type { TurnCredentialFactory } from '../../src/application/ports/turn-credential-factory.js';
import type { UserDirectoryRepository } from '../../src/application/ports/user-directory-repository.js';
import type { EffectiveSettingsResolver } from '../../src/application/ports/effective-settings-resolver.js';
import { joinMeeting } from '../../src/application/use-cases/join-meeting.js';
import { admitParticipant } from '../../src/application/use-cases/meeting-host-actions.js';

// Quien entra a una reunión que ya se graba (o con el pedido abierto) acepta antes de entrar.

const HOUR = 3_600_000;
const host = { userId: randomUUID(), displayName: 'Host' };

function scenario(options: { recording?: 'Requesting' | 'Recording' | 'Ready'; waitingRoom?: boolean; transcript?: boolean } = {}) {
  const scheduled = Meeting.schedule({ tenantId: randomUUID(), title: 'Consulta', host, requireWaitingRoom: options.waitingRoom ?? false });
  if (!scheduled.isSuccess) throw new Error(scheduled.error.message);
  const meeting = scheduled.value;
  meeting.start({ hostUserId: host.userId });
  const stored = { snapshot: meeting.toSnapshot() };
  const save = vi.fn(async (m: Meeting) => {
    stored.snapshot = m.toSnapshot();
  });
  const meetings = {
    findById: async () => Meeting.rehydrate(stored.snapshot),
    findByShortCode: async () => null,
    save,
  } as unknown as MeetingRepository;

  let session: RecordingSession | null = null;
  const setRecording = (state: 'Requesting' | 'Recording' | 'Ready') => {
    const requested = RecordingSession.request({
      tenantId: meeting.tenantId,
      scope: RecordingScope.Meeting,
      scopeId: meeting.id,
      requestedByUserId: host.userId,
      now: new Date(Date.now() - 1000),
    });
    if (!requested.isSuccess) throw new Error();
    session = RecordingSession.rehydrate({ ...requested.value.toSnapshot(), state });
  };
  if (options.recording) setRecording(options.recording);

  const entries: RecordingConsentEntry[] = [];
  const recordingConsents: RecordingConsentRepository = {
    append: async (entry) => void entries.push(entry),
    listByScope: async () => entries,
  };
  const events: { eventType: string }[] = [];
  const deps = {
    meetings,
    passcodes: { hash: async (p: string) => p, verify: async (h: string, p: string) => h === p },
    publisher: { enqueue: async (e: { eventType: string }) => void events.push(e) },
    conversations: { save: async () => undefined, findById: async () => null, findByUniquenessKey: async () => null } as unknown as ConversationRepository,
    turn: { issue: () => ({ iceServers: [], expiresAtUtc: new Date(0).toISOString() }) } as unknown as TurnCredentialFactory,
    userDirectory: { findByUserId: async () => null } as unknown as UserDirectoryRepository,
    recordingSessions: { findLatestByScope: async () => session },
    recordingConsents,
    effectiveSettings: {
      resolve: async () => ({ meeting: { guestsAllowed: true }, recording: { meetingTranscriptEnabled: options.transcript ?? true } }),
    } as unknown as Pick<EffectiveSettingsResolver, 'resolve'>,
  };
  const join = (userId: string, extra: { recordingConsent?: boolean } = {}) =>
    joinMeeting(
      { tenantId: meeting.tenantId, correlationId: randomUUID(), meetingId: meeting.id, user: { userId, displayName: 'Ana' }, ...extra },
      deps,
    );
  const statusOf = (userId: string) => stored.snapshot.participants.find((p) => p.userId === userId)?.status ?? null;
  const admit = (userId: string) =>
    admitParticipant(
      { tenantId: meeting.tenantId, correlationId: randomUUID(), meetingId: meeting.id, hostUserId: host.userId, targetUserId: userId },
      deps,
    );
  return { meeting, deps, join, admit, statusOf, save, entries, events, setRecording };
}

const codeOf = (r: { isSuccess: boolean; error?: { code: string } }) => (r.isSuccess ? 'ok' : r.error?.code);

describe('entrar a una reunión que ya se graba', () => {
  it.each(['Requesting', 'Recording'] as const)('sin aceptar no entra (%s)', async (recording) => {
    const s = scenario({ recording });
    const late = randomUUID();
    const result = await s.join(late);
    expect(codeOf(result)).toBe('Meeting.Recording.ConsentRequired');
    expect(s.statusOf(late)).toBeNull();
    expect(s.save).not.toHaveBeenCalled();
    expect(s.entries).toHaveLength(0);
  });

  it('el aviso dice si la grabación también se transcribe', async () => {
    const params = async (transcript: boolean) => {
      const result = await scenario({ recording: 'Recording', transcript }).join(randomUUID());
      return result.isSuccess ? null : result.error.params;
    };
    expect(await params(true)).toEqual({ transcriptEnabled: true });
    expect(await params(false)).toEqual({ transcriptEnabled: false });
  });

  it('al aceptar entra y su permiso queda guardado y publicado', async () => {
    const s = scenario({ recording: 'Recording' });
    const late = randomUUID();
    const result = await s.join(late, { recordingConsent: true });
    expect(codeOf(result)).toBe('ok');
    expect(result.isSuccess && result.value.recordingConsentRecorded).toBe(true);
    expect(s.statusOf(late)).toBe('Joined');
    expect(s.entries.map((e) => [e.userId, e.response])).toEqual([[late, 'Accepted']]);
    expect(s.events.map((e) => e.eventType)).toContain('communication.meeting.recording_consent_recorded.v1');
  });

  it('quien ya aceptó esta grabación vuelve a entrar sin otra pregunta', async () => {
    const s = scenario({ recording: 'Recording' });
    const late = randomUUID();
    await s.join(late, { recordingConsent: true });
    const again = await s.join(late);
    expect(codeOf(again)).toBe('ok');
    expect(s.entries).toHaveLength(1);
  });

  it('un permiso de una grabación anterior no vale para la nueva', async () => {
    const s = scenario({ recording: 'Recording' });
    const late = randomUUID();
    const old = RecordingConsentEntry.record({
      tenantId: s.meeting.tenantId,
      scope: RecordingScope.Meeting,
      scopeId: s.meeting.id,
      userId: late,
      response: 'Accepted',
      respondedAtUtc: new Date(Date.now() - HOUR),
    });
    if (old.isSuccess) s.entries.push(old.value);
    expect(codeOf(await s.join(late))).toBe('Meeting.Recording.ConsentRequired');
  });

  it('a quien pidió grabar no se le pregunta, y con la grabación terminada a nadie', async () => {
    expect(codeOf(await scenario({ recording: 'Recording' }).join(host.userId))).toBe('ok');
    expect(codeOf(await scenario({ recording: 'Ready' }).join(randomUUID()))).toBe('ok');
    expect(codeOf(await scenario().join(randomUUID()))).toBe('ok');
  });

  it('aceptar sin ninguna grabación en curso no guarda un permiso', async () => {
    const s = scenario();
    expect(codeOf(await s.join(randomUUID(), { recordingConsent: true }))).toBe('ok');
    expect(s.entries).toHaveLength(0);
  });
});

describe('admitir desde la sala de espera con la grabación en curso', () => {
  it('quien esperaba antes de que empezara a grabarse no pasa hasta aceptar', async () => {
    const s = scenario({ waitingRoom: true });
    const waiting = randomUUID();
    expect(codeOf(await s.join(waiting))).toBe('ok');
    s.setRecording('Recording');

    expect(codeOf(await s.admit(waiting))).toBe('Meeting.Recording.ParticipantConsentPending');
    expect(s.statusOf(waiting)).toBe('Waiting');

    expect(codeOf(await s.join(waiting, { recordingConsent: true }))).toBe('ok');
    expect(s.statusOf(waiting)).toBe('Waiting');
    expect(codeOf(await s.admit(waiting))).toBe('ok');
    expect(s.statusOf(waiting)).toBe('Joined');
  });
});
