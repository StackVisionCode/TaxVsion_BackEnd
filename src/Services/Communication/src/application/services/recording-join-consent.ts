import { Result, makeError } from '../../domain/shared/result.js';
import { RecordingScope, isConsentBoundRecordingState } from '../../domain/recording/recording-session-state.js';
import type { EffectiveSettingsResolver } from '../ports/effective-settings-resolver.js';
import type { RecordingConsentRepository, RecordingSessionRepository } from '../ports/recording-repository.js';

export interface RecordingJoinConsentDeps {
  readonly recordingSessions?: Pick<RecordingSessionRepository, 'findLatestByScope'> | undefined;
  readonly recordingConsents?: RecordingConsentRepository | undefined;
  readonly effectiveSettings?: Pick<EffectiveSettingsResolver, 'resolve'> | undefined;
}

/**
 * F1-05: hay una grabación pedida o en curso y esta persona todavía no la aceptó. Quien la pidió y
 * quien ya aceptó ESTA grabación (D-71) no se vuelven a preguntar.
 */
export async function needsRecordingConsent(
  deps: RecordingJoinConsentDeps,
  input: { tenantId: string; meetingId: string; userId: string },
): Promise<boolean> {
  if (!deps.recordingSessions) return false;
  const session = await deps.recordingSessions.findLatestByScope(input.tenantId, RecordingScope.Meeting, input.meetingId);
  if (!session || !isConsentBoundRecordingState(session.sessionState)) return false;
  if (session.requestedByUserId === input.userId) return false;
  if (!deps.recordingConsents) return true;

  const requestedAtMs = session.toSnapshot().requestedAtUtc.getTime();
  const answers = (await deps.recordingConsents.listByScope(input.tenantId, RecordingScope.Meeting, input.meetingId))
    .map((entry) => entry.toSnapshot())
    .filter((e) => e.userId === input.userId && e.response !== 'Requested' && e.respondedAtUtc.getTime() >= requestedAtMs);
  return answers.at(-1)?.response !== 'Accepted';
}

/** Rechazo de la entrada: el cliente muestra el aviso (con la transcripción, CG-03) y reintenta al aceptar. */
export async function recordingConsentRequired(deps: RecordingJoinConsentDeps, tenantId: string): Promise<Result<never>> {
  return Result.fail(
    makeError('Meeting.Recording.ConsentRequired', 'This meeting is being recorded. Allow the recording to join.', {
      transcriptEnabled: await recordingTranscriptEnabled(deps, tenantId),
    }),
  );
}

/** Sin resolver (tests viejos) rige el default, encendido. */
export async function recordingTranscriptEnabled(deps: RecordingJoinConsentDeps, tenantId: string): Promise<boolean> {
  if (!deps.effectiveSettings) return true;
  return (await deps.effectiveSettings.resolve(tenantId)).recording.meetingTranscriptEnabled;
}
