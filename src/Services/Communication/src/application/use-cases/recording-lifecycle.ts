import type { UserCommunicationPreferencesRepository } from '../ports/user-communication-preferences-repository.js';
import { declareFileSource, recordingResourceType, relatedCustomerOf } from '../services/file-source-declarer.js';
import {
  callRecordingViewers,
  recordingClientCandidates,
  type PortalRecordingAccessDeps,
  type RecordingSubject,
} from '../services/recording-visibility.js';
import { FileSourceRoles } from '../../contracts/events/cloudstorage-events.js';
import { speakerTranscriptLanguage } from './speaker-transcript-language.js';
import { randomUUID } from 'node:crypto';
import { logger } from '../../infrastructure/logger/logger.js';
import { Result, makeError } from '../../domain/shared/result.js';
import type { RecordingSession } from '../../domain/recording/recording-session.js';
import {
  RecordingCaptureMode,
  RecordingScope,
  RecordingStopReason,
  type RecordingStopReason as RecordingStopReasonType,
} from '../../domain/recording/recording-session-state.js';
import { TranscriptArtifact } from '../../domain/recording/transcript-artifact.js';
import { MeetingEventScope, MeetingEventType } from '../../domain/meetings/meeting-event-log.js';
import type { MeetingRepository } from '../ports/meeting-repository.js';
import type { CallRepository } from '../ports/call-repository.js';
import type { RecordingSessionRepository } from '../ports/recording-repository.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { EffectiveSettingsResolver } from '../ports/effective-settings-resolver.js';
import type { TranscriptArtifactRepository } from '../ports/transcript-artifact-repository.js';
import type { SfuService } from '../ports/sfu-service.js';
import type { RecordingCaptureService } from '../services/recording-capture.service.js';
import { recordMeetingEvent, type MeetingEventLogDeps } from './meeting-event-log-writer.js';
import {
  MeetingEventTypes,
  type MeetingRecordingFailedEvent,
  type MeetingRecordingLimitReachedEvent,
  type MeetingRecordingProcessingStartedEvent,
  type MeetingRecordingReadyEvent,
  type MeetingRecordingStoppedEvent,
  type RecordingAudioTrackRef,
} from '../../contracts/events/meeting-events.js';
import {
  CallEventTypes,
  type CallRecordingFailedEvent,
  type CallRecordingLimitReachedEvent,
  type CallRecordingProcessingStartedEvent,
  type CallRecordingReadyEvent,
  type CallRecordingStoppedEvent,
} from '../../contracts/events/call-events.js';
import {
  MeetingSocketEvents,
  type MeetingRecordingLimitWarningDto,
  type MeetingRecordingStateChangedDto,
} from '../../contracts/socket/meeting-socket-events.js';
import {
  CallSocketEvents,
  type CallRecordingCaptureRequestedDto,
  type CallRecordingCaptureStoppedDto,
  type CallRecordingLimitWarningDto,
  type CallRecordingStateChangedDto,
} from '../../contracts/socket/call-socket-events.js';
import type { RecordingComposedPayload, RecordingCompositionFailedPayload } from '../../contracts/events/recording-events.js';
import { findRecordingTranscript } from '../services/recording-transcript-lookup.js';
import { recordingStateOf } from '../services/meeting-recording-state.js';
import { recordingLocalDate } from '../services/recording-local-date.js';
import type { CommunicationQuotas } from '../services/communication-quotas.js';
import type { TenantTimeZoneStore } from '../ports/tenant-time-zone-store.js';

/**
 * F7: transiciones de la grabacion que dispara el SISTEMA (captura server-side, limite, fin de la
 * reunion/llamada, recorder, CloudStorage) y sus avisos. Las que dispara una persona (pedir, parar,
 * consentir, adjuntar) siguen en sus use cases y llaman aqui para lo comun.
 */
export interface RecordingLifecycleDeps extends MeetingEventLogDeps {
  readonly meetings: MeetingRepository;
  readonly calls: CallRepository;
  readonly recordingSessions: RecordingSessionRepository;
  readonly publisher: IntegrationEventPublisher;
  readonly emitter?: RealtimeEmitter | undefined;
  readonly effectiveSettings: Pick<EffectiveSettingsResolver, 'resolve'>;
  readonly capture?: RecordingCaptureService | undefined;
  readonly transcripts?: TranscriptArtifactRepository | undefined;
  readonly sfu?: Pick<SfuService, 'getRouterRtpCapabilities' | 'closeMeeting'> | undefined;
  /** Idioma de voz de cada participante para su pista (INV-T01). */
  readonly userPreferences?: Pick<UserCommunicationPreferencesRepository, 'find'> | undefined;
  /** P25: zona de la oficina para la fecha local de los archivos nuevos. */
  readonly tenantTimeZones?: Pick<TenantTimeZoneStore, 'find'> | undefined;
  /** COM-009: minutos de grabación y de transcripción en el libro. */
  readonly quotas?: RecordingQuotas | undefined;
  /** Para no avisar de la grabación al cliente que no puede verla. */
  readonly userPermissions?: PortalRecordingAccessDeps['userPermissions'];
}

/** Lo que la grabación usa del libro de cuotas. */
export type RecordingQuotas = Pick<
    CommunicationQuotas,
    'reserveRecording' | 'settleRecording' | 'releaseRecording' | 'reserveTranscript' | 'commitTranscript' | 'releaseTranscript'
  >;

const envelope = <T>(correlationId: string, payload: T) => ({
  eventId: randomUUID(),
  correlationId,
  emittedAtUtc: new Date().toISOString(),
  payload,
});

/** `recording.state_changed` con lo que el front necesita para el REC, la cuenta regresiva y el motivo. */
export function emitRecordingState(
  deps: Pick<RecordingLifecycleDeps, 'emitter'>,
  session: RecordingSession,
  correlationId: string,
  reason?: string | null,
): void {
  if (!deps.emitter) return;
  const s = session.toSnapshot();
  const base = recordingStateOf(session, reason);
  if (s.scope === RecordingScope.Meeting) {
    const dto: MeetingRecordingStateChangedDto = { meetingId: s.scopeId, ...base };
    deps.emitter.emitToMeeting({ tenantId: s.tenantId, meetingId: s.scopeId, event: MeetingSocketEvents.RecordingStateChanged, envelope: envelope(correlationId, dto) });
  } else {
    const dto: CallRecordingStateChangedDto = { callId: s.scopeId, ...base };
    deps.emitter.emitToCall({ tenantId: s.tenantId, callId: s.scopeId, event: CallSocketEvents.RecordingStateChanged, envelope: envelope(correlationId, dto) });
  }
}

async function logRecordingEvent(
  deps: RecordingLifecycleDeps,
  session: RecordingSession,
  type: MeetingEventType,
  correlationId: string,
  payload?: Record<string, unknown>,
  actorUserId?: string | null,
): Promise<void> {
  const s = session.toSnapshot();
  await recordMeetingEvent(deps, {
    tenantId: s.tenantId,
    meetingId: s.scopeId,
    scope: s.scope === RecordingScope.Meeting ? MeetingEventScope.Meeting : MeetingEventScope.Call,
    type,
    actorUserId: actorUserId ?? null,
    payload: payload ?? null,
    correlationId,
  });
}

/** Capture mode y limite efectivos al arrancar (T-35, C-03). */
export async function resolveRecordingStart(
  deps: Pick<RecordingLifecycleDeps, 'effectiveSettings' | 'capture'>,
  input: { tenantId: string; scope: RecordingScope; callKind?: 'Audio' | 'Video' },
): Promise<{ captureMode: RecordingCaptureMode; maxDurationSeconds: number }> {
  const effective = await deps.effectiveSettings.resolve(input.tenantId);
  const minutes =
    input.scope === RecordingScope.Meeting
      ? effective.recording.maxMinutesMeeting
      : input.callKind === 'Video'
        ? effective.recording.maxMinutesVideoCall
        : effective.recording.maxMinutesAudioCall;
  return {
    captureMode: effective.recording.serverSide ? RecordingCaptureMode.Server : RecordingCaptureMode.Client,
    maxDurationSeconds: minutes * 60,
  };
}

/**
 * Tras guardar la sesion en Recording: si es server-side, abre el recorder y engancha las pistas.
 * Llamadas (D-56): pide a ambos clientes que publiquen al router de la llamada (solo envio).
 */
export async function beginServerCapture(session: RecordingSession, deps: RecordingLifecycleDeps, correlationId: string): Promise<void> {
  const s = session.toSnapshot();
  // Actor = quien pidió grabar (la ficha muestra "X started recording").
  await logRecordingEvent(
    deps,
    session,
    MeetingEventType.RecordingStarted,
    correlationId,
    { captureMode: s.captureMode, maxDurationSeconds: s.maxDurationSeconds },
    s.requestedByUserId,
  );
  if (s.captureMode !== RecordingCaptureMode.Server) return;
  if (!deps.capture) {
    await failRecording(session, 'RecorderUnavailable', deps, correlationId);
    return;
  }
  const begun = await deps.capture.begin(session);
  if (!begun.isSuccess) {
    await failRecording(session, begun.error.code.replace(/^Recording\./, ''), deps, correlationId);
    return;
  }
  if (s.scope === RecordingScope.Call && deps.emitter && deps.sfu) {
    const effective = await deps.effectiveSettings.resolve(s.tenantId);
    const call = await deps.calls.findById(s.tenantId, s.scopeId);
    const dto: CallRecordingCaptureRequestedDto = {
      callId: s.scopeId,
      routerRtpCapabilities: await deps.sfu.getRouterRtpCapabilities(s.scopeId),
      captureVideo: effective.recording.videoEnabled && call?.toSnapshot().kind === 'Video',
    };
    deps.emitter.emitToCall({ tenantId: s.tenantId, callId: s.scopeId, event: CallSocketEvents.RecordingCaptureRequested, envelope: envelope(correlationId, dto) });
  }
}

/**
 * Tras guardar la sesion en Stopping (usuario, limite o fin): server-side suelta los taps y pide
 * componer → Composing; el cliente (fallback) sube y adjunta por su cuenta.
 */
export async function afterRecordingStopped(session: RecordingSession, deps: RecordingLifecycleDeps, correlationId: string): Promise<void> {
  const s = session.toSnapshot();
  await logRecordingEvent(deps, session, MeetingEventType.RecordingStopped, correlationId, { reason: s.stopReason });
  await settleRecordingMinutes(deps, s);
  if (s.captureMode !== RecordingCaptureMode.Server) return;
  if (s.scope === RecordingScope.Call && deps.emitter) {
    const dto: CallRecordingCaptureStoppedDto = { callId: s.scopeId };
    deps.emitter.emitToCall({ tenantId: s.tenantId, callId: s.scopeId, event: CallSocketEvents.RecordingCaptureStopped, envelope: envelope(correlationId, dto) });
  }
  if (!deps.capture) {
    await failRecording(session, 'RecorderUnavailable', deps, correlationId);
    return;
  }
  const stopped = await deps.capture.stop(session, s.stopReason ?? RecordingStopReason.User);
  await closeCallCaptureRouter(deps, s.scope, s.scopeId);
  if (!stopped.isSuccess) {
    await failRecording(session, stopped.error.code.replace(/^Recording\./, ''), deps, correlationId);
    return;
  }
  const composing = session.beginComposing();
  if (!composing.isSuccess) {
    logger.warn({ err: composing.error, sessionId: s.id }, 'beginComposing failed');
    return;
  }
  await deps.recordingSessions.save(session);
  emitRecordingState(deps, session, correlationId);
}

/** D-56: la llamada grabada publica a un router propio (id = callId); se cierra al soltar la captura. */
async function closeCallCaptureRouter(deps: Pick<RecordingLifecycleDeps, 'sfu'>, scope: RecordingScope, scopeId: string): Promise<void> {
  if (scope !== RecordingScope.Call || !deps.sfu) return;
  await deps.sfu.closeMeeting(scopeId).catch((err: unknown) => logger.warn({ err, callId: scopeId }, 'closing call capture router failed'));
}

/** Corte de sistema (limite, fin de la reunion o llamada): sin actor humano. */
export async function stopRecordingBySystem(
  input: { tenantId: string; scope: RecordingScope; scopeId: string; reason: RecordingStopReasonType; correlationId: string },
  deps: RecordingLifecycleDeps,
): Promise<Result<void>> {
  const session = await deps.recordingSessions.findLatestByScope(input.tenantId, input.scope, input.scopeId);
  if (!session || session.sessionState !== 'Recording') return Result.okVoid();
  const now = new Date();
  const stopped = session.stop(now, input.reason);
  if (!stopped.isSuccess) return stopped;
  await deps.recordingSessions.save(session);
  const s = session.toSnapshot();
  const elapsedSeconds = s.startedAtUtc ? Math.max(0, Math.floor((now.getTime() - s.startedAtUtc.getTime()) / 1000)) : 0;
  if (s.scope === RecordingScope.Meeting) {
    const event: MeetingRecordingStoppedEvent = {
      eventId: randomUUID(),
      eventType: MeetingEventTypes.RecordingStopped,
      tenantId: s.tenantId,
      correlationId: input.correlationId,
      occurredOnUtc: now.toISOString(),
      meetingId: s.scopeId,
      stoppedByUserId: s.requestedByUserId,
      stoppedAtUtc: now.toISOString(),
      elapsedSeconds,
    };
    await deps.publisher.enqueue(event);
  } else {
    const event: CallRecordingStoppedEvent = {
      eventId: randomUUID(),
      eventType: CallEventTypes.RecordingStopped,
      tenantId: s.tenantId,
      correlationId: input.correlationId,
      occurredOnUtc: now.toISOString(),
      callId: s.scopeId,
      stoppedByUserId: s.requestedByUserId,
      stoppedAtUtc: now.toISOString(),
      elapsedSeconds,
    };
    await deps.publisher.enqueue(event);
  }
  if (input.reason === RecordingStopReason.LimitReached) {
    await publishLimitReached(session, deps, input.correlationId, now);
  }
  emitRecordingState(deps, session, input.correlationId);
  await afterRecordingStopped(session, deps, input.correlationId);
  return Result.okVoid();
}

async function publishLimitReached(session: RecordingSession, deps: RecordingLifecycleDeps, correlationId: string, now: Date): Promise<void> {
  const s = session.toSnapshot();
  await logRecordingEvent(deps, session, MeetingEventType.RecordingLimitReached, correlationId, { maxDurationSeconds: s.maxDurationSeconds });
  const common = { eventId: randomUUID(), tenantId: s.tenantId, correlationId, occurredOnUtc: now.toISOString(), maxDurationSeconds: s.maxDurationSeconds ?? 0, stoppedAtUtc: now.toISOString() };
  if (s.scope === RecordingScope.Meeting) {
    const event: MeetingRecordingLimitReachedEvent = { ...common, eventType: MeetingEventTypes.RecordingLimitReached, meetingId: s.scopeId };
    await deps.publisher.enqueue(event);
  } else {
    const event: CallRecordingLimitReachedEvent = { ...common, eventType: CallEventTypes.RecordingLimitReached, callId: s.scopeId };
    await deps.publisher.enqueue(event);
  }
}

/** Aviso unico antes del corte (T-35). */
export async function warnRecordingLimit(session: RecordingSession, deps: RecordingLifecycleDeps, now: Date): Promise<void> {
  const warned = session.warnLimit(now);
  if (!warned.isSuccess) return;
  await deps.recordingSessions.save(session);
  const s = session.toSnapshot();
  const limit = session.limitAtUtc() ?? now;
  const correlationId = `recording-limit:${s.id}`;
  const remainingSeconds = Math.max(0, Math.round((limit.getTime() - now.getTime()) / 1000));
  await logRecordingEvent(deps, session, MeetingEventType.RecordingLimitWarning, correlationId, { remainingSeconds });
  if (!deps.emitter) return;
  if (s.scope === RecordingScope.Meeting) {
    const dto: MeetingRecordingLimitWarningDto = { meetingId: s.scopeId, remainingSeconds, stopsAtUtc: limit.toISOString() };
    deps.emitter.emitToMeeting({ tenantId: s.tenantId, meetingId: s.scopeId, event: MeetingSocketEvents.RecordingLimitWarning, envelope: envelope(correlationId, dto) });
  } else {
    const dto: CallRecordingLimitWarningDto = { callId: s.scopeId, remainingSeconds, stopsAtUtc: limit.toISOString() };
    deps.emitter.emitToCall({ tenantId: s.tenantId, callId: s.scopeId, event: CallSocketEvents.RecordingLimitWarning, envelope: envelope(correlationId, dto) });
  }
}

/** Failed + aviso + evento de integracion (Notification avisa al host). Idempotente con sesiones terminales. */
export async function failRecording(session: RecordingSession, reason: string, deps: RecordingLifecycleDeps, correlationId: string): Promise<void> {
  const before = session.toSnapshot();
  if (session.restoreAfterFailedRecomposition()) {
    // Recomposición fallida de una grabación ya lista: el video anterior sigue vigente, no hay nada que avisar.
    await deps.recordingSessions.save(session);
    logger.warn({ sessionId: session.id, reason }, 'recomposition failed; the previous recording stays available');
    emitRecordingState(deps, session, correlationId);
    return;
  }
  const failed = session.fail({ reason });
  if (!failed.isSuccess) return;
  await deps.recordingSessions.save(session);
  await deps.quotas?.releaseRecording({ tenantId: before.tenantId, sessionId: before.id });
  if (before.captureMode === RecordingCaptureMode.Server && deps.capture && (before.state === 'Recording' || before.state === 'Stopping' || before.state === 'Requesting')) {
    await deps.capture.abort(session);
  }
  if (before.captureMode === RecordingCaptureMode.Server && before.scope === RecordingScope.Call) {
    // El cliente suelta su publicador de captura; el router propio de la llamada ya no sirve.
    if (deps.emitter) {
      const dto: CallRecordingCaptureStoppedDto = { callId: before.scopeId };
      deps.emitter.emitToCall({ tenantId: before.tenantId, callId: before.scopeId, event: CallSocketEvents.RecordingCaptureStopped, envelope: envelope(correlationId, dto) });
    }
    await closeCallCaptureRouter(deps, before.scope, before.scopeId);
  }
  await logRecordingEvent(deps, session, MeetingEventType.RecordingFailed, correlationId, { reason });
  const failedAtUtc = new Date().toISOString();
  if (before.scope === RecordingScope.Meeting) {
    const meeting = await deps.meetings.findById(before.tenantId, before.scopeId);
    const event: MeetingRecordingFailedEvent = {
      eventId: randomUUID(),
      eventType: MeetingEventTypes.RecordingFailed,
      tenantId: before.tenantId,
      correlationId,
      occurredOnUtc: failedAtUtc,
      meetingId: before.scopeId,
      reason,
      failedAtUtc,
      hostUserId: meeting?.hostUserId ?? before.requestedByUserId,
    };
    await deps.publisher.enqueue(event);
  } else {
    const call = await deps.calls.findById(before.tenantId, before.scopeId);
    const snap = call?.toSnapshot();
    const event: CallRecordingFailedEvent = {
      eventId: randomUUID(),
      eventType: CallEventTypes.RecordingFailed,
      tenantId: before.tenantId,
      correlationId,
      occurredOnUtc: failedAtUtc,
      callId: before.scopeId,
      reason,
      failedAtUtc,
      callerUserId: snap?.callerUserId ?? before.requestedByUserId,
      calleeUserId: snap?.calleeUserId ?? before.requestedByUserId,
    };
    await deps.publisher.enqueue(event);
  }
  emitRecordingState(deps, session, correlationId, reason);
}

/**
 * Pide el transcript al worker (si el plan lo incluye): pistas por hablante cuando existen, idioma y
 * vocabulario de la oficina y el limite para su timeout. Crea/reinicia el TranscriptArtifact.
 */
export async function requestTranscript(session: RecordingSession, deps: RecordingLifecycleDeps, correlationId: string): Promise<void> {
  const s = session.toSnapshot();
  if (!s.recordingFileId) return;
  const effective = await deps.effectiveSettings.resolve(s.tenantId);
  if (!effective.recording.transcriptEnabled) return;
  // CG-03 (D-76, D-81): la oficina puede apagar la transcripción de reuniones y llamadas.
  if (!effective.recording.meetingTranscriptEnabled) return;
  const quota = await reserveTranscriptMinutes(deps, s);

  if (deps.transcripts) {
    const existing = await findRecordingTranscript(deps.transcripts, session);
    const artifact = existing ?? TranscriptArtifact.start({ tenantId: s.tenantId, scope: s.scope, scopeId: s.scopeId, recordingSessionId: s.id });
    if (existing) existing.restart();
    // Sin minutos no se encola: el transcript queda fallido con el motivo.
    if (!quota.isSuccess) artifact.fail(TRANSCRIPT_QUOTA_FAILURE);
    await deps.transcripts.save(artifact);
  }
  if (!quota.isSuccess) {
    logger.info({ sessionId: s.id, code: quota.error.code }, 'transcript not queued: no transcription minutes left');
    return;
  }

  // INV-T01 R-7: si el host eligió idioma para la reunión, rige para todos; si no, el de cada uno.
  const meetingLanguage =
    s.scope === RecordingScope.Meeting
      ? ((await deps.meetings.findById(s.tenantId, s.scopeId))?.toSnapshot().transcriptLanguage ?? null)
      : null;
  const audioTracks = await audioTrackRefs(session, deps, meetingLanguage);
  const startedAtUtc = new Date().toISOString();
  const localDate = await recordingLocalDate(deps.tenantTimeZones, s.tenantId, s.startedAtUtc ?? new Date());
  const extra = {
    ...(audioTracks.length > 0 ? { audioTracks } : {}),
    ...(localDate ? { recordingLocalDate: localDate } : {}),
    language: meetingLanguage ?? effective.recording.transcriptLanguage,
    prompt: effective.recording.transcriptPrompt,
    ...(s.maxDurationSeconds ? { maxDurationSeconds: s.maxDurationSeconds } : {}),
    timeoutFactorPct: effective.recording.workerTimeoutFactorPct,
  };
  if (s.scope === RecordingScope.Meeting) {
    const event: MeetingRecordingProcessingStartedEvent = {
      eventId: randomUUID(),
      eventType: MeetingEventTypes.RecordingProcessingStarted,
      tenantId: s.tenantId,
      correlationId,
      occurredOnUtc: startedAtUtc,
      meetingId: s.scopeId,
      recordingFileId: s.recordingFileId,
      startedAtUtc,
      ...extra,
    };
    await deps.publisher.enqueue(event);
  } else {
    const event: CallRecordingProcessingStartedEvent = {
      eventId: randomUUID(),
      eventType: CallEventTypes.RecordingProcessingStarted,
      tenantId: s.tenantId,
      correlationId,
      occurredOnUtc: startedAtUtc,
      callId: s.scopeId,
      recordingFileId: s.recordingFileId,
      startedAtUtc,
      ...extra,
    };
    await deps.publisher.enqueue(event);
  }
}

/** Pistas del manifest con el nombre del participante (el transcript etiqueta por hablante sin diarizar). */
async function audioTrackRefs(
  session: RecordingSession,
  deps: RecordingLifecycleDeps,
  meetingLanguage: string | null,
): Promise<RecordingAudioTrackRef[]> {
  const s = session.toSnapshot();
  const tracks = s.tracksManifest?.audioTracks ?? [];
  if (tracks.length === 0) return [];
  const names = new Map<string, string>();
  if (s.scope === RecordingScope.Meeting) {
    const meeting = await deps.meetings.findById(s.tenantId, s.scopeId);
    for (const p of meeting?.toSnapshot().participants ?? []) names.set(p.userId, p.displayName);
  } else {
    const call = await deps.calls.findById(s.tenantId, s.scopeId);
    for (const p of call?.toSnapshot().participants ?? []) names.set(p.userId, p.displayName);
  }
  const languages = new Map<string, string | null>();
  for (const userId of new Set(tracks.map((t) => t.userId))) {
    languages.set(userId, meetingLanguage ?? (await speakerTranscriptLanguage(deps.userPreferences, s.tenantId, userId)));
  }
  return tracks.map((t) => {
    // La pantalla puede traer audio en cualquier idioma (un video): siempre auto.
    const language = t.source === 'screen' ? 'auto' : languages.get(t.userId);
    return {
      fileId: t.fileId,
      userId: t.userId,
      displayName: (names.get(t.userId) ?? 'Participant') + (t.source === 'screen' ? ' (screen)' : ''),
      startOffsetMs: t.startOffsetMs,
      ...(language ? { language } : {}),
    };
  });
}

/**
 * D-71: Meeting/Call apuntan al archivo de la grabacion mas reciente que ya tiene uno; una grabacion
 * anterior que termina de componerse tarde no pisa a una posterior.
 */
export async function isNewestWithFile(session: RecordingSession, deps: Pick<RecordingLifecycleDeps, 'recordingSessions'>): Promise<boolean> {
  const all = await deps.recordingSessions.listByScope(session.toSnapshot().tenantId, session.scope, session.scopeId);
  return !all.some((other) => {
    const o = other.toSnapshot();
    return other.sequence > session.sequence && (o.composedFileId !== null || o.recordingFileId !== null);
  });
}

/** Recorder: compuesto subido → Processing; Meeting/Call apuntan al compuesto; se pide el transcript. */
export async function handleRecordingComposed(
  payload: RecordingComposedPayload,
  env: { tenantId: string; correlationId?: string | null },
  deps: RecordingLifecycleDeps,
): Promise<void> {
  const correlationId = env.correlationId ?? `recording:${payload.sessionId}`;
  // D-71: por id; puede llegar cuando otra grabacion de la misma reunion ya empezo.
  const session = await deps.recordingSessions.findById(env.tenantId, payload.sessionId);
  if (!session || session.scope !== payload.scope || session.scopeId !== payload.scopeId) {
    logger.warn({ sessionId: payload.sessionId }, 'recording.composed for an unknown session');
    return;
  }
  // Mismo compuesto otra vez (reentrega, o el barrido ya lo aplicó): nada que hacer.
  if (session.toSnapshot().composedFileId === payload.composedFileId && session.sessionState !== 'Composing') return;
  const lateFrom = session.sessionState === 'Composing' ? null : session.sessionState;
  const composed = session.composed({
    composedFileId: payload.composedFileId,
    composedSizeBytes: payload.composedSizeBytes,
    format: payload.format,
    durationSeconds: payload.durationSeconds,
    manifest: { audioTracks: payload.audioTracks, videoTrackCount: payload.videoTrackCount },
  });
  if (!composed.isSuccess) {
    logger.warn({ err: composed.error, sessionId: payload.sessionId }, 'recording.composed could not be applied');
    return;
  }
  if (lateFrom) logger.warn({ sessionId: payload.sessionId, from: lateFrom }, 'late composed file recovered the recording');
  await deps.recordingSessions.save(session);
  if (await isNewestWithFile(session, deps)) {
    if (payload.scope === RecordingScope.Meeting) {
      const meeting = await deps.meetings.findById(env.tenantId, payload.scopeId);
      if (meeting && meeting.setRecordingFile(payload.composedFileId).isSuccess) await deps.meetings.save(meeting);
    } else {
      const call = await deps.calls.findById(env.tenantId, payload.scopeId);
      if (call && call.setRecordingFile(payload.composedFileId).isSuccess) await deps.calls.save(call);
    }
  }
  emitRecordingState(deps, session, correlationId);
  await requestTranscript(session, deps, correlationId);
}

export async function handleCompositionFailed(
  payload: RecordingCompositionFailedPayload,
  env: { tenantId: string; correlationId?: string | null },
  deps: RecordingLifecycleDeps,
): Promise<void> {
  const session = await deps.recordingSessions.findById(env.tenantId, payload.sessionId);
  if (!session || session.scope !== payload.scope || session.scopeId !== payload.scopeId) return;
  logger.warn({ sessionId: payload.sessionId, reason: payload.reason, error: payload.errorMessage }, 'recording composition failed');
  await failRecording(session, payload.reason, deps, env.correlationId ?? `recording:${payload.sessionId}`);
}

/** CloudStorage marco Available el archivo de la grabacion → Ready (T-34) + aviso + recording_ready. */
export async function markRecordingFileAvailable(
  input: { tenantId: string; fileId: string; correlationId?: string | null },
  deps: RecordingLifecycleDeps,
): Promise<void> {
  const session = await deps.recordingSessions.findByRecordingFileId(input.tenantId, input.fileId);
  if (!session || session.sessionState !== 'Processing') return;
  const correlationId = input.correlationId ?? `recording:${session.id}`;
  const s0 = session.toSnapshot();
  if (s0.scope === RecordingScope.Meeting) {
    const meeting = await deps.meetings.findById(input.tenantId, s0.scopeId);
    if (!meeting) return;
    const ready = meeting.markRecordingReady({ session });
    if (!ready.isSuccess) return;
    await deps.recordingSessions.save(session);
    const s = session.toSnapshot();
    const snap = meeting.toSnapshot();
    const event: MeetingRecordingReadyEvent = {
      eventId: randomUUID(),
      eventType: MeetingEventTypes.RecordingReady,
      tenantId: input.tenantId,
      correlationId,
      occurredOnUtc: (s.readyAtUtc ?? new Date()).toISOString(),
      meetingId: s.scopeId,
      recordingFileId: s.recordingFileId ?? input.fileId,
      durationSeconds: s.durationSeconds ?? 0,
      participantCount: snap.participants.length,
      readyAtUtc: (s.readyAtUtc ?? new Date()).toISOString(),
      hostUserId: snap.hostUserId,
      meetingTitle: snap.title,
    };
    await deps.publisher.enqueue(event);
    await declareRecordingFile(deps, { scope: 'Meeting', meeting }, s.scopeId, s.recordingFileId ?? input.fileId, correlationId);
  } else {
    const call = await deps.calls.findById(input.tenantId, s0.scopeId);
    if (!call) return;
    const ready = call.markRecordingReady({ session });
    if (!ready.isSuccess) return;
    await deps.recordingSessions.save(session);
    const s = session.toSnapshot();
    const snap = call.toSnapshot();
    const event: CallRecordingReadyEvent = {
      eventId: randomUUID(),
      eventType: CallEventTypes.RecordingReady,
      tenantId: input.tenantId,
      correlationId,
      occurredOnUtc: (s.readyAtUtc ?? new Date()).toISOString(),
      callId: s.scopeId,
      recordingFileId: s.recordingFileId ?? input.fileId,
      durationSeconds: s.durationSeconds ?? 0,
      readyAtUtc: (s.readyAtUtc ?? new Date()).toISOString(),
      callerUserId: snap.callerUserId,
      calleeUserId: snap.calleeUserId,
      notifyUserIds: await callRecordingViewers(snap, deps),
    };
    await deps.publisher.enqueue(event);
    await declareRecordingFile(deps, { scope: 'Call', call }, s.scopeId, s.recordingFileId ?? input.fileId, correlationId);
  }
  await logRecordingEvent(deps, session, MeetingEventType.RecordingReady, correlationId, { fileId: input.fileId });
  emitRecordingState(deps, session, correlationId);
  await retryTranscriptWithoutAudio(session, deps, correlationId);
}

/** Con la cuota llena el worker no pudo bajar el audio (esperaba espacio): ya disponible, se pide otra vez. */
async function retryTranscriptWithoutAudio(session: RecordingSession, deps: RecordingLifecycleDeps, correlationId: string): Promise<void> {
  const transcript = deps.transcripts ? (await findRecordingTranscript(deps.transcripts, session))?.toSnapshot() : undefined;
  if (transcript?.state === 'Failed' && transcript.failureReason === 'DownloadFailed') await requestTranscript(session, deps, correlationId);
}

/** Biblioteca de archivos: la grabación lista nace de su llamada o reunión. */
async function declareRecordingFile(
  deps: Pick<RecordingLifecycleDeps, 'publisher'>,
  subject: RecordingSubject,
  scopeId: string,
  fileId: string,
  correlationId: string,
): Promise<void> {
  await declareFileSource(deps.publisher, {
    tenantId: subject.scope === 'Call' ? subject.call.tenantId : subject.meeting.tenantId,
    correlationId,
    fileId,
    resourceType: recordingResourceType(subject.scope),
    resourceId: scopeId,
    role: FileSourceRoles.Recording,
    relatedCustomerId: relatedCustomerOf(recordingClientCandidates(subject)),
  });
}

/** CloudStorage rechazo el archivo (virus, escaneo fallido, politica, cuota) → Failed. */
export async function markRecordingFileRejected(
  input: { tenantId: string; fileId: string; reason: string; correlationId?: string | null },
  deps: RecordingLifecycleDeps,
): Promise<void> {
  const session = await deps.recordingSessions.findByRecordingFileId(input.tenantId, input.fileId);
  if (!session || session.sessionState !== 'Processing') return;
  await failRecording(session, input.reason, deps, input.correlationId ?? `recording:${session.id}`);
}

/** El recorder ya tiene una composición de esa sesión en cola o corriendo. */
const COMPOSITION_IN_PROGRESS = 'Recording.CompositionInProgress';

/**
 * Recompose (PlatformOnly): vuelve a componer desde el spool del recorder con la politica vigente. Sirve
 * también para una composición atascada. Repetirlo no encola dos trabajos: el recorder es quien sabe si
 * ya hay uno, y en ese caso la sesión se queda (o se pone) en Composing esperando ese resultado.
 */
export async function recomposeRecording(
  input: { tenantId: string; scope: RecordingScope; scopeId: string; correlationId: string; sequence?: number | undefined; now?: Date },
  deps: RecordingLifecycleDeps,
): Promise<Result<void>> {
  // D-71: sin número se toma la más reciente; con número, esa grabación de la reunión o llamada.
  const session =
    input.sequence === undefined
      ? await deps.recordingSessions.findLatestByScope(input.tenantId, input.scope, input.scopeId)
      : ((await deps.recordingSessions.listByScope(input.tenantId, input.scope, input.scopeId)).find((s) => s.sequence === input.sequence) ?? null);
  if (!session) return Result.fail(makeError('Recording.NotFound', 'Recording not found.'));
  if (!deps.capture) return Result.fail(makeError('Recording.RecorderUnavailable', 'The recording service is not available.'));
  const allowed = session.canRecompose();
  if (!allowed.isSuccess) return allowed;
  const requested = await deps.capture.recompose(session);
  if (!requested.isSuccess) {
    // Ya en Composing y el recorder ocupado: no cambia nada, se informa tal cual.
    if (requested.error.code !== COMPOSITION_IN_PROGRESS || session.sessionState === 'Composing') return requested;
    logger.info({ sessionId: session.id }, 'recompose adopted the composition already running in the recorder');
  }
  const begin = session.beginRecomposing(input.now);
  if (!begin.isSuccess) return begin;
  await deps.recordingSessions.save(session);
  emitRecordingState(deps, session, input.correlationId);
  return Result.okVoid();
}

export interface RecordingDiagnosis {
  readonly recording: {
    readonly sessionId: string;
    readonly tenantId: string;
    readonly sequence: number;
    readonly state: string;
    readonly captureMode: string;
    readonly failureReason: string | null;
    readonly stoppedAtUtc: string | null;
    readonly composingSinceUtc: string | null;
    readonly composedAtUtc: string | null;
    readonly readyAtUtc: string | null;
    readonly recordingFileId: string | null;
    readonly durationSeconds: number | null;
    readonly tracksPurgedAtUtc: string | null;
    readonly purgedAtUtc: string | null;
  };
  /** Lo que el recorder dice de la sesión; `recorder` null = sin respuesta o sin la sesión. */
  readonly recorderStatus: string;
  readonly recorder: unknown;
}

/** Soporte (PlatformOnly): estado de la grabación aquí y en el recorder, para decidir si recomponer. */
export async function diagnoseRecording(
  session: RecordingSession,
  deps: Pick<RecordingLifecycleDeps, 'capture'>,
): Promise<RecordingDiagnosis> {
  const s = session.toSnapshot();
  const iso = (d: Date | null) => (d ? d.toISOString() : null);
  const report = s.captureMode === RecordingCaptureMode.Server && deps.capture ? await deps.capture.compositionStatus(session) : null;
  return {
    recording: {
      sessionId: s.id,
      tenantId: s.tenantId,
      sequence: s.sequence,
      state: s.state,
      captureMode: s.captureMode,
      failureReason: s.failureReason,
      stoppedAtUtc: iso(s.stoppedAtUtc),
      composingSinceUtc: iso(s.composingSinceUtc),
      composedAtUtc: iso(s.composedAtUtc),
      readyAtUtc: iso(s.readyAtUtc),
      recordingFileId: s.recordingFileId,
      durationSeconds: s.durationSeconds,
      tracksPurgedAtUtc: iso(s.tracksPurgedAtUtc),
      purgedAtUtc: iso(s.purgedAtUtc),
    },
    recorderStatus: report?.status ?? 'unknown',
    recorder: report?.recorder ?? null,
  };
}

/** Dependencias opcionales que los use cases de grabacion reenvian (tests viejos no las pasan). */
export interface RecordingLifecycleOptionalDeps extends MeetingEventLogDeps {
  readonly meetings?: MeetingRepository | undefined;
  readonly calls?: CallRepository | undefined;
  readonly effectiveSettings?: Pick<EffectiveSettingsResolver, 'resolve'> | undefined;
  readonly capture?: RecordingCaptureService | undefined;
  readonly transcripts?: TranscriptArtifactRepository | undefined;
  readonly sfu?: Pick<SfuService, 'getRouterRtpCapabilities' | 'closeMeeting'> | undefined;
  readonly userPreferences?: Pick<UserCommunicationPreferencesRepository, 'find'> | undefined;
  readonly tenantTimeZones?: Pick<TenantTimeZoneStore, 'find'> | undefined;
  readonly quotas?: RecordingQuotas | undefined;
  readonly userPermissions?: PortalRecordingAccessDeps['userPermissions'];
}

/** Arma las deps del ciclo de vida si estan completas; sin resolver/repositorios = comportamiento previo a F7. */
export function lifecycleFrom(
  deps: RecordingLifecycleOptionalDeps & {
    recordingSessions: RecordingSessionRepository;
    publisher: IntegrationEventPublisher;
    emitter?: RealtimeEmitter | undefined;
  },
): RecordingLifecycleDeps | null {
  if (!deps.effectiveSettings || !deps.meetings || !deps.calls) return null;
  return {
    meetings: deps.meetings,
    calls: deps.calls,
    recordingSessions: deps.recordingSessions,
    publisher: deps.publisher,
    emitter: deps.emitter,
    effectiveSettings: deps.effectiveSettings,
    capture: deps.capture,
    transcripts: deps.transcripts,
    sfu: deps.sfu,
    meetingEvents: deps.meetingEvents,
    userPreferences: deps.userPreferences,
    tenantTimeZones: deps.tenantTimeZones,
    quotas: deps.quotas,
    userPermissions: deps.userPermissions,
  };
}

/**
 * Fin de la reunion o llamada con grabacion activa: corte de sistema best-effort (nunca rompe el cierre).
 * Sin las deps del ciclo de vida (tests viejos) no hace nada.
 */
export async function stopRecordingOnEnd(
  deps: RecordingLifecycleOptionalDeps & {
    recordingSessions?: RecordingSessionRepository | undefined;
    publisher: IntegrationEventPublisher;
    emitter?: RealtimeEmitter | undefined;
  },
  input: { tenantId: string; scope: RecordingScope; scopeId: string; reason: RecordingStopReasonType; correlationId: string },
): Promise<void> {
  if (!deps.recordingSessions) return;
  const lifecycle = lifecycleFrom({ ...deps, recordingSessions: deps.recordingSessions });
  if (!lifecycle) return;
  await stopRecordingBySystem(input, lifecycle).catch((err: unknown) =>
    logger.warn({ err, scope: input.scope, scopeId: input.scopeId }, 'stop recording on end failed'),
  );
}

/** Motivo del transcript que no se encoló por falta de minutos. */
export const TRANSCRIPT_QUOTA_FAILURE = 'TranscriptMinutesExceeded';

/** Operación del libro para el transcript de una grabación: un reintento del mismo trabajo no reserva otra vez. */
export function transcriptOperationId(recordingSessionId: string): string {
  return `transcript:${recordingSessionId}`;
}

/** COM-009: reserva el tope por grabación al pedirla (antes de guardar la sesión). */
export async function reserveRecordingMinutes(
  deps: { effectiveSettings?: Pick<EffectiveSettingsResolver, 'resolve'> | undefined; quotas?: RecordingQuotas | undefined },
  session: RecordingSession,
  callKind?: 'Audio' | 'Video',
): Promise<Result<void>> {
  if (!deps.quotas || !deps.effectiveSettings) return Result.okVoid();
  const s = session.toSnapshot();
  const start = await resolveRecordingStart({ effectiveSettings: deps.effectiveSettings }, { tenantId: s.tenantId, scope: s.scope, ...(callKind ? { callKind } : {}) });
  return deps.quotas.reserveRecording({ tenantId: s.tenantId, sessionId: s.id, capMinutes: Math.ceil(start.maxDurationSeconds / 60) });
}

// Al detenerse: los minutos grabados quedan confirmados y el resto del tope se libera.
async function settleRecordingMinutes(deps: RecordingLifecycleDeps, s: ReturnType<RecordingSession['toSnapshot']>): Promise<void> {
  if (!deps.quotas || !s.startedAtUtc) return;
  const stoppedAt = s.stoppedAtUtc ?? new Date();
  const recordedSeconds = Math.max(0, Math.floor((stoppedAt.getTime() - s.startedAtUtc.getTime()) / 1000));
  await deps.quotas.settleRecording({ tenantId: s.tenantId, sessionId: s.id, recordedSeconds });
}

// La duración ya se conoce al encolar: la compuesta o, si no, la grabada.
async function reserveTranscriptMinutes(deps: RecordingLifecycleDeps, s: ReturnType<RecordingSession['toSnapshot']>): Promise<Result<void>> {
  if (!deps.quotas) return Result.okVoid();
  const recorded = s.startedAtUtc && s.stoppedAtUtc ? Math.floor((s.stoppedAtUtc.getTime() - s.startedAtUtc.getTime()) / 1000) : 0;
  const seconds = s.durationSeconds ?? recorded;
  return deps.quotas.reserveTranscript({ tenantId: s.tenantId, operationId: transcriptOperationId(s.id), seconds });
}
