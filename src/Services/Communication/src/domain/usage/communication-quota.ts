import { makeError, type DomainError } from '../shared/result.js';

/** Claves que Communication mide con su libro (COM-009 y PB-07). */
export const CommunicationQuotaKeys = {
  RecordingMinutes: 'communication.recording_minutes_per_period',
  TranscriptMinutes: 'communication.transcript_minutes_per_period',
  ConcurrentMeetings: 'communication.max_concurrent_meetings',
  ConcurrentCalls: 'communication.max_concurrent_calls',
  CallMinutes: 'communication.max_monthly_minutes',
} as const;

export type CommunicationQuotaKey = (typeof CommunicationQuotaKeys)[keyof typeof CommunicationQuotaKeys];

/** Minutos que cuenta una duración: un minuto empezado cuenta entero. */
export function minutesOf(seconds: number): number {
  return Math.max(0, Math.ceil(seconds / 60));
}

/** Umbral cruzado al subir el consumo (80 avisa, 100 agota); null si no cruzó ninguno o es ilimitado. */
export function crossedThreshold(before: number, after: number, limit: number | null): 80 | 100 | null {
  if (limit === null || limit <= 0 || after <= before) return null;
  if (before >= limit) return null;
  if (after >= limit) return 100;
  return before * 100 < limit * 80 && after * 100 >= limit * 80 ? 80 : null;
}

interface QuotaExceededData {
  readonly limit: number;
  readonly used: number;
  readonly resetsAtUtc: Date | null;
}

/** Errores de cuota que ve la oficina (`04` §11): el CRM decide por `code` y lee `params`. */
export const CommunicationQuotaErrors = {
  recordingMinutesExceeded(data: QuotaExceededData): DomainError {
    return makeError(
      'Communication.Quota.RecordingMinutesExceeded',
      `Your office has used all ${data.limit} recording minutes for this period.`,
      {
        key: CommunicationQuotaKeys.RecordingMinutes,
        limit: data.limit,
        used: data.used,
        ...resetParam(data),
      },
    );
  },
  transcriptMinutesExceeded(data: QuotaExceededData): DomainError {
    return makeError(
      'Communication.Quota.TranscriptMinutesExceeded',
      `Your office has used all ${data.limit} transcription minutes for this period.`,
      {
        key: CommunicationQuotaKeys.TranscriptMinutes,
        limit: data.limit,
        used: data.used,
        ...resetParam(data),
      },
    );
  },
  meetingsExceeded(data: { limit: number; used: number }): DomainError {
    return makeError(
      'Communication.Concurrency.MeetingsExceeded',
      `Your office can run ${data.limit} meetings at the same time. Try again when one ends.`,
      { key: CommunicationQuotaKeys.ConcurrentMeetings, limit: data.limit, used: data.used },
    );
  },
  /** `message` sigue siendo la variante, como antes (el CRM la lee); los datos van en `params`. */
  callLimitReached(variant: 'concurrent' | 'monthly', data: QuotaExceededData): DomainError {
    const key =
      variant === 'concurrent' ? CommunicationQuotaKeys.ConcurrentCalls : CommunicationQuotaKeys.CallMinutes;
    const resets = resetParam(data);
    return variant === 'concurrent'
      ? makeError('Call.LimitReached', 'concurrent', {
          variant,
          key,
          limit: data.limit,
          used: data.used,
          ...resets,
        })
      : makeError('Call.LimitReached', 'monthly', {
          variant,
          key,
          limit: data.limit,
          used: data.used,
          ...resets,
        });
  },
};

// Sin reinicio (concurrencia) el error no lleva fecha.
function resetParam(data: QuotaExceededData): { resetsAtUtc?: string } {
  return data.resetsAtUtc ? { resetsAtUtc: data.resetsAtUtc.toISOString() } : {};
}
