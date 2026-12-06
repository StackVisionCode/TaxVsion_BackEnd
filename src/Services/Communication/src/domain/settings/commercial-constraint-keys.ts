import { makeError, Result } from '../shared/result.js';
import type { TenantCommunicationConstraintsPatch } from './tenant-communication-constraints.js';

/**
 * DV2-15: techos por oficina que duplican una clave comercial del catálogo de entitlements
 * (`EntitlementKeyRegistry`). Su excepción por oficina vive solo en Subscription; aquí solo se pueden quitar.
 */
export const COMMERCIAL_CONSTRAINT_KEYS = {
  maxMeetingParticipants: 'communication.max_participants_per_meeting',
  maxMeetingDurationMinutes: 'communication.max_meeting_minutes',
  maxRecordingMinutesMeeting: 'communication.max_recording_minutes.meeting',
  maxRecordingMinutesAudioCall: 'communication.max_recording_minutes.audio_call',
  maxRecordingMinutesVideoCall: 'communication.max_recording_minutes.video_call',
  recordingAllowed: 'communication.recording_enabled',
} as const satisfies Partial<Record<keyof TenantCommunicationConstraintsPatch, string>>;

/** Rechaza un valor en una clave comercial; null (quitar la excepción vieja) sí se acepta. */
export function rejectCommercialKeys(patch: TenantCommunicationConstraintsPatch): Result<void> {
  const keys = Object.entries(COMMERCIAL_CONSTRAINT_KEYS)
    .filter(([field]) => {
      const value = patch[field as keyof TenantCommunicationConstraintsPatch];
      return value !== undefined && value !== null;
    })
    .map(([, key]) => key);
  if (keys.length === 0) return Result.okVoid();
  return Result.fail(
    makeError(
      'Constraints.CommercialKeyNotAllowed',
      `These limits are sold through the subscription; set an office exception there: ${keys.join(', ')}.`,
      { keys: keys.join(',') },
    ),
  );
}
