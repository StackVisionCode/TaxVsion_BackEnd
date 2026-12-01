import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../shared/result.js';
import { CallKind } from './call-kind.js';
import { CallStatus, isTerminal } from './call-status.js';
import { CallParticipant, type CallParticipantSnapshot } from './call-participant.js';
import { isConnectedQuality, type ConnectionQuality, type MediaStatus } from './media-status.js';
import { RecordingSession } from '../recording/recording-session.js';
import { RecordingScope, type RecordingCaptureMode, type RecordingStopReason } from '../recording/recording-session-state.js';
import { RecordingConsentEntry } from '../recording/recording-consent-entry.js';
import type { RecordingConsentEntryStatus } from '../recording/recording-consent.js';

export type CallEndReason = 'Hangup' | 'Missed' | 'Rejected' | 'Cancelled' | 'IceFailed' | 'MaxDurationReached' | 'Abandoned';

export interface CallSnapshot {
  readonly id: string;
  readonly tenantId: string;
  readonly kind: CallKind;
  readonly status: CallStatus;
  readonly callerUserId: string;
  readonly calleeUserId: string;
  readonly conversationId: string | null;
  readonly ringingAtUtc: Date;
  readonly acceptedAtUtc: Date | null;
  readonly startedAtUtc: Date | null;
  readonly endedAtUtc: Date | null;
  readonly endReason: CallEndReason | null;
  readonly durationSeconds: number | null;
  readonly recordingRequested: boolean;
  readonly recordingFileId: string | null;
  readonly transcriptFileId: string | null;
  // F4 (INV-12 H-3): tope de minutos del plan aplicado al aceptar; null = sin tope.
  readonly maxDurationMinutes: number | null;
  readonly endsAtUtc: Date | null;
  readonly lastDurationWarningSeconds: number | null;
  // Momento en que una llamada de audio pasó a video; null si nació en video o nunca pasó.
  readonly videoStartedAtUtc?: Date | null;
  readonly createdAtUtc: Date;
  readonly updatedAtUtc: Date;
  readonly participants: readonly CallParticipantSnapshot[];
}

export class Call {
  private state: CallSnapshot;
  private participants: CallParticipant[];

  private constructor(snapshot: CallSnapshot) {
    this.state = snapshot;
    this.participants = snapshot.participants.map(CallParticipant.rehydrate);
  }

  static rehydrate(snapshot: CallSnapshot): Call {
    return new Call(snapshot);
  }

  /**
   * Inicia una llamada. El caller entra automaticamente como participante con
   * JoinOrder=1; el callee se une al aceptar (JoinOrder=2). Regla del plan:
   * el que joinOrder MAYOR es el peer "polite" en perfect negotiation.
   */
  static initiate(input: {
    tenantId: string;
    kind: CallKind;
    caller: { userId: string; displayName: string; customerId?: string | null };
    callee: { userId: string; displayName: string };
    conversationId?: string | null;
    recordingRequested?: boolean;
    now?: Date;
  }): Result<Call> {
    if (input.caller.userId === input.callee.userId) {
      return Result.fail(makeError('Call.SelfCall', 'Cannot call yourself.'));
    }
    const now = input.now ?? new Date();
    const callId = randomUUID();

    const callerParticipant = CallParticipant.create({
      callId,
      tenantId: input.tenantId,
      userId: input.caller.userId,
      displayName: input.caller.displayName,
      role: 'Caller',
      joinOrder: 1,
      audioDefault: true,
      videoDefault: input.kind === 'Video',
      customerId: input.caller.customerId ?? null,
      now,
    });

    const snapshot: CallSnapshot = {
      id: callId,
      tenantId: input.tenantId,
      kind: input.kind,
      status: CallStatus.Ringing,
      callerUserId: input.caller.userId,
      calleeUserId: input.callee.userId,
      conversationId: input.conversationId ?? null,
      ringingAtUtc: now,
      acceptedAtUtc: null,
      startedAtUtc: null,
      endedAtUtc: null,
      endReason: null,
      durationSeconds: null,
      recordingRequested: input.recordingRequested ?? false,
      recordingFileId: null,
      transcriptFileId: null,
      maxDurationMinutes: null,
      endsAtUtc: null,
      lastDurationWarningSeconds: null,
      createdAtUtc: now,
      updatedAtUtc: now,
      participants: [callerParticipant.toSnapshot()],
    };
    return Result.ok(new Call(snapshot));
  }

  accept(input: { byUserId: string; calleeDisplayName: string; calleeCustomerId?: string | null; maxDurationMinutes?: number | null; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Ringing) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot accept a call in status ${this.state.status}.`));
    }
    if (input.byUserId !== this.state.calleeUserId) {
      return Result.fail(makeError('Call.AcceptForbidden', 'Only the callee can accept the call.'));
    }
    const now = input.now ?? new Date();
    const calleeParticipant = CallParticipant.create({
      callId: this.state.id,
      tenantId: this.state.tenantId,
      userId: this.state.calleeUserId,
      displayName: input.calleeDisplayName,
      role: 'Callee',
      joinOrder: 2,
      audioDefault: true,
      videoDefault: this.state.kind === 'Video',
      customerId: input.calleeCustomerId ?? null,
      now,
    });
    this.participants.push(calleeParticipant);
    // El tope vigente del plan se fija al aceptar: las llamadas en curso conservan el suyo.
    const maxDurationMinutes = input.maxDurationMinutes ?? null;
    this.state = {
      ...this.state,
      status: CallStatus.Accepted,
      acceptedAtUtc: now,
      maxDurationMinutes,
      endsAtUtc: maxDurationMinutes ? new Date(now.getTime() + maxDurationMinutes * 60_000) : null,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  markActive(now: Date = new Date()): Result<void> {
    if (this.state.status !== CallStatus.Accepted) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot mark active from ${this.state.status}.`));
    }
    this.state = {
      ...this.state,
      status: CallStatus.Active,
      startedAtUtc: now,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  reject(input: { byUserId: string; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Ringing) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot reject a call in ${this.state.status}.`));
    }
    if (input.byUserId !== this.state.calleeUserId) {
      return Result.fail(makeError('Call.RejectForbidden', 'Only the callee can reject the call.'));
    }
    const now = input.now ?? new Date();
    this.state = {
      ...this.state,
      status: CallStatus.Rejected,
      endedAtUtc: now,
      endReason: 'Rejected',
      durationSeconds: 0,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  cancel(input: { byUserId: string; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Ringing) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot cancel a call in ${this.state.status}.`));
    }
    if (input.byUserId !== this.state.callerUserId) {
      return Result.fail(makeError('Call.CancelForbidden', 'Only the caller can cancel the call.'));
    }
    const now = input.now ?? new Date();
    this.state = {
      ...this.state,
      status: CallStatus.Cancelled,
      endedAtUtc: now,
      endReason: 'Cancelled',
      durationSeconds: 0,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  markMissed(now: Date = new Date()): Result<void> {
    if (this.state.status !== CallStatus.Ringing) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot mark missed from ${this.state.status}.`));
    }
    this.state = {
      ...this.state,
      status: CallStatus.MissedCall,
      endedAtUtc: now,
      endReason: 'Missed',
      durationSeconds: 0,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  end(input: { byUserId: string; reason?: CallEndReason; now?: Date }): Result<void> {
    if (
      this.state.status !== CallStatus.Accepted &&
      this.state.status !== CallStatus.Active
    ) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot end a call in ${this.state.status}.`));
    }
    if (input.byUserId !== this.state.callerUserId && input.byUserId !== this.state.calleeUserId) {
      return Result.fail(makeError('Call.EndForbidden', 'Only caller or callee can end the call.'));
    }
    const now = input.now ?? new Date();
    const start = this.state.startedAtUtc ?? this.state.acceptedAtUtc ?? this.state.ringingAtUtc;
    const durationSeconds = Math.max(0, Math.floor((now.getTime() - start.getTime()) / 1000));

    this.participants.forEach((p) => {
      if (!p.hasLeft) p.markLeft(now);
    });

    this.state = {
      ...this.state,
      status: CallStatus.Ended,
      endedAtUtc: now,
      endReason: input.reason ?? 'Hangup',
      durationSeconds,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  /** F4: fin decidido por el servidor (tope de minutos). No exige actor. */
  endBySystem(input: { reason: 'MaxDurationReached'; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Accepted && this.state.status !== CallStatus.Active) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot end a call in ${this.state.status}.`));
    }
    const now = input.now ?? new Date();
    const start = this.state.startedAtUtc ?? this.state.acceptedAtUtc ?? this.state.ringingAtUtc;
    this.participants.forEach((p) => {
      if (!p.hasLeft) p.markLeft(now);
    });
    this.state = {
      ...this.state,
      status: CallStatus.Ended,
      endedAtUtc: now,
      endReason: input.reason,
      durationSeconds: Math.max(0, Math.floor((now.getTime() - start.getTime()) / 1000)),
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  /**
   * Cierre de una llamada abierta sin nadie conectado (reinicio del servidor, cierre perdido). La duración
   * va hasta la última vez que hubo alguien (`lastSeenAt`); si la media nunca arrancó, es 0.
   */
  abandon(input: { lastSeenAt: Date; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Accepted && this.state.status !== CallStatus.Active) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot abandon a call in ${this.state.status}.`));
    }
    const now = input.now ?? new Date();
    const started = this.state.startedAtUtc;
    this.participants.forEach((p) => {
      if (!p.hasLeft) p.markLeft(input.lastSeenAt);
    });
    this.state = {
      ...this.state,
      status: CallStatus.Ended,
      endedAtUtc: input.lastSeenAt,
      endReason: 'Abandoned',
      durationSeconds: started ? Math.max(0, Math.floor((input.lastSeenAt.getTime() - started.getTime()) / 1000)) : 0,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  /** Segundos hasta el corte; null si la llamada no esta en curso o no tiene tope. */
  remainingSeconds(now: Date = new Date()): number | null {
    if ((this.state.status !== CallStatus.Accepted && this.state.status !== CallStatus.Active) || !this.state.endsAtUtc) return null;
    return Math.ceil((this.state.endsAtUtc.getTime() - now.getTime()) / 1000);
  }

  /** Aviso 10/5/1 idempotente (mismo criterio que Meeting.markDurationWarning). */
  markDurationWarning(input: { thresholdSeconds: number; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Accepted && this.state.status !== CallStatus.Active) {
      return Result.fail(makeError('Call.InvalidTransition', 'Only an ongoing call gets duration warnings.'));
    }
    const last = this.state.lastDurationWarningSeconds;
    if (last !== null && input.thresholdSeconds >= last) {
      return Result.fail(makeError('Call.NoOp', 'This warning was already sent.'));
    }
    this.state = { ...this.state, lastDurationWarningSeconds: input.thresholdSeconds, updatedAtUtc: input.now ?? new Date() };
    return Result.okVoid();
  }

  fail(input: { reason: CallEndReason; now?: Date }): Result<void> {
    if (isTerminal(this.state.status)) {
      return Result.fail(makeError('Call.InvalidTransition', `Cannot fail a terminal call (${this.state.status}).`));
    }
    const now = input.now ?? new Date();
    this.participants.forEach((p) => {
      if (!p.hasLeft) p.markLeft(now);
    });
    this.state = {
      ...this.state,
      status: CallStatus.Failed,
      endedAtUtc: now,
      endReason: input.reason,
      durationSeconds:
        this.state.startedAtUtc
          ? Math.max(0, Math.floor((now.getTime() - this.state.startedAtUtc.getTime()) / 1000))
          : 0,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  /**
   * Fase Backend 7 — upgrade audio→video. Solo valido si la llamada esta
   * `Active` y es una llamada de audio (no downgrade video→audio, no upgrade
   * antes de aceptar). El signaling WebRTC lo resuelve el frontend via
   * renegociacion (offer/answer con la nueva track de video); el server solo
   * cambia `kind` para consumers/analytics y para que futuros joiners sepan
   * que la conversacion es Video.
   */
  upgradeToVideo(input: { actorUserId: string; now?: Date }): Result<void> {
    if (this.state.status !== CallStatus.Active) {
      return Result.fail(
        makeError('Call.Upgrade.InvalidState', `Cannot upgrade a call in status ${this.state.status}.`),
      );
    }
    if (this.state.kind === CallKind.Video) {
      return Result.fail(makeError('Call.Upgrade.AlreadyVideo', 'Call is already a video call.'));
    }
    if (!this.isParticipant(input.actorUserId)) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const now = input.now ?? new Date();
    this.state = { ...this.state, kind: CallKind.Video, videoStartedAtUtc: now, updatedAtUtc: now };
    return Result.okVoid();
  }

  /**
   * Fase Backend 7 — screen share con senal dedicada (no piggy-back en
   * media_status). Invariante 1:1: solo un participante puede compartir a la
   * vez. Devuelve el `startedAtUtc` para que el use case lo publique en el
   * evento sin re-leer el snapshot.
   */
  startScreenShare(input: { actorUserId: string; now?: Date }): Result<{ startedAtUtc: Date }> {
    if (this.state.status !== CallStatus.Active) {
      return Result.fail(
        makeError('Call.ScreenShare.InvalidState', `Cannot start screen share in status ${this.state.status}.`),
      );
    }
    const participant = this.participants.find((p) => p.userId === input.actorUserId);
    if (!participant) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const otherSharing = this.participants.find((p) => p.userId !== input.actorUserId && p.screenSharing);
    if (otherSharing) {
      return Result.fail(
        makeError(
          'Call.ScreenShare.AnotherActive',
          'Another participant is already screen sharing. Stop that first.',
        ),
      );
    }
    const now = input.now ?? new Date();
    const startResult = participant.startScreenSharing(now);
    if (!startResult.isSuccess) return Result.fail(startResult.error);
    this.state = {
      ...this.state,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.ok({ startedAtUtc: now });
  }

  /**
   * Solo el que empezo el screen share puede pararlo (mismo criterio que
   * `attachCallRecording` en Fase 4). Si la llamada termina antes, el
   * `end()`/`fail()` ya cierra a todos los participantes — no hace falta
   * un stop implicito aca.
   */
  stopScreenShare(input: {
    actorUserId: string;
    now?: Date;
  }): Result<{ startedAtUtc: Date; stoppedAtUtc: Date; durationSeconds: number }> {
    const participant = this.participants.find((p) => p.userId === input.actorUserId);
    if (!participant) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const stopResult = participant.stopScreenSharing();
    if (!stopResult.isSuccess) return Result.fail(stopResult.error);
    const now = input.now ?? new Date();
    const durationSeconds = Math.max(0, Math.floor((now.getTime() - stopResult.value.startedAtUtc.getTime()) / 1000));
    this.state = {
      ...this.state,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.ok({ startedAtUtc: stopResult.value.startedAtUtc, stoppedAtUtc: now, durationSeconds });
  }

  applyMediaStatus(input: { byUserId: string; status: MediaStatus }): Result<void> {
    if (this.state.status !== CallStatus.Active && this.state.status !== CallStatus.Accepted) {
      return Result.fail(
        makeError('Call.MediaStatus.InvalidState', `Cannot update media status while ${this.state.status}.`),
      );
    }
    const participant = this.participants.find((p) => p.userId === input.byUserId);
    if (!participant) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const result = participant.applyMediaStatus(input.byUserId, input.status);
    if (!result.isSuccess) return result;
    this.state = {
      ...this.state,
      updatedAtUtc: new Date(),
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    return Result.okVoid();
  }

  reportConnectionQuality(input: { byUserId: string; quality: ConnectionQuality; now?: Date }): Result<void> {
    const participant = this.participants.find((p) => p.userId === input.byUserId);
    if (!participant) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const now = input.now ?? new Date();
    participant.updateConnectionQuality(input.quality);
    this.state = {
      ...this.state,
      updatedAtUtc: now,
      participants: this.participants.map((p) => p.toSnapshot()),
    };
    // La primera calidad real solo sale con WebRTC conectado: ahí empieza la conversación.
    if (this.state.status === CallStatus.Accepted && isConnectedQuality(input.quality)) {
      this.markActive(now);
    }
    return Result.okVoid();
  }

  attachRecording(fileId: string): Result<void> {
    if (this.state.status !== CallStatus.Ended && this.state.status !== CallStatus.Active) {
      return Result.fail(
        makeError('Call.Recording.InvalidState', `Cannot attach recording in status ${this.state.status}.`),
      );
    }
    if (this.state.recordingFileId !== null) {
      return Result.fail(makeError('Call.Recording.Duplicate', 'Recording already attached.'));
    }
    this.state = {
      ...this.state,
      recordingFileId: fileId,
      updatedAtUtc: new Date(),
    };
    return Result.okVoid();
  }

  /**
   * Adjunta el transcript STT generado por el worker de transcripts a partir
   * de `recordingFileId`. Mismo criterio que attachRecording (Ended o Active)
   * — la premisa original de "el transcript siempre llega con la call ya
   * Ended" no se sostiene: el pipeline de transcripcion (download+ffmpeg+
   * whisper.cpp) es asincronico y puede tardar mas de lo que tarda la call
   * en terminar realmente, y TranscriptReady llegaba con la call todavia
   * Active — attachCallTranscript quedaba huerfano (Call.Transcript.InvalidState,
   * warn-and-drop en el consumer, sin retry) aunque el archivo ya existiera
   * en CloudStorage.
   */
  /**
   * F7: archivo de la grabacion server-side (compuesto). A diferencia de `attachRecording` (cliente,
   * una sola vez), un recompuesto reemplaza al anterior: la fuente de verdad es la RecordingSession.
   */
  setRecordingFile(fileId: string): Result<void> {
    if (this.state.status !== CallStatus.Ended && this.state.status !== CallStatus.Active) {
      return Result.fail(makeError('Call.Recording.InvalidState', `Cannot set the recording in status ${this.state.status}.`));
    }
    this.state = { ...this.state, recordingFileId: fileId, updatedAtUtc: new Date() };
    return Result.okVoid();
  }

  /** F7: transcript v2 (o reproceso) reemplaza al anterior; el estado vive en TranscriptArtifact. */
  setTranscriptFile(fileId: string): Result<void> {
    if (this.state.status !== CallStatus.Ended && this.state.status !== CallStatus.Active) {
      return Result.fail(makeError('Call.Transcript.InvalidState', `Cannot set the transcript in status ${this.state.status}.`));
    }
    this.state = { ...this.state, transcriptFileId: fileId, updatedAtUtc: new Date() };
    return Result.okVoid();
  }

  /** F7 (T-37): la retencion borro los archivos de una grabacion; solo se sueltan si son los que se muestran (D-71). */
  clearRecordingFiles(files: { recordingFileId: string | null; transcriptFileId: string | null }): void {
    const recordingFileId = files.recordingFileId !== null && this.state.recordingFileId === files.recordingFileId ? null : this.state.recordingFileId;
    const transcriptFileId = files.transcriptFileId !== null && this.state.transcriptFileId === files.transcriptFileId ? null : this.state.transcriptFileId;
    this.state = { ...this.state, recordingFileId, transcriptFileId, updatedAtUtc: new Date() };
  }

  attachTranscript(fileId: string): Result<void> {
    if (this.state.status !== CallStatus.Ended && this.state.status !== CallStatus.Active) {
      return Result.fail(
        makeError('Call.Transcript.InvalidState', `Cannot attach transcript in status ${this.state.status}.`),
      );
    }
    if (this.state.transcriptFileId !== null) {
      return Result.fail(makeError('Call.Transcript.Duplicate', 'Transcript already attached.'));
    }
    this.state = {
      ...this.state,
      transcriptFileId: fileId,
      updatedAtUtc: new Date(),
    };
    return Result.okVoid();
  }

  // ------------------------------------------------------------------
  // Recording consent + state machine (Fase Backend 2) — ver docblock
  // equivalente en meeting.ts. Call no tiene concepto de host: la autorizacion
  // es simplemente "es caller o callee" (isParticipant), y la policy por
  // default en Fase Backend 4 sera AllAcceptedRequired (solo 2 partes, sin
  // ambiguedad de "no respondio").
  // ------------------------------------------------------------------

  requestRecording(input: {
    actorUserId: string;
    existingSession: RecordingSession | null;
    now?: Date;
  }): Result<{ session: RecordingSession; participantUserIds: readonly string[] }> {
    if (!this.isParticipant(input.actorUserId)) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    if (input.existingSession !== null) {
      return Result.fail(
        makeError('Call.Recording.AlreadyRequested', 'A recording session already exists for this call.'),
      );
    }
    const sessionResult = RecordingSession.request({
      tenantId: this.state.tenantId,
      scope: RecordingScope.Call,
      scopeId: this.state.id,
      requestedByUserId: input.actorUserId,
      now: input.now ?? new Date(),
    });
    if (!sessionResult.isSuccess) return sessionResult;
    return Result.ok({
      session: sessionResult.value,
      participantUserIds: [this.state.callerUserId, this.state.calleeUserId],
    });
  }

  recordConsent(input: {
    userId: string;
    response: RecordingConsentEntryStatus;
    respondedAtUtc?: Date;
    now?: Date;
  }): Result<RecordingConsentEntry> {
    if (!this.isParticipant(input.userId)) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    return RecordingConsentEntry.record({
      tenantId: this.state.tenantId,
      scope: RecordingScope.Call,
      scopeId: this.state.id,
      userId: input.userId,
      response: input.response,
      respondedAtUtc: input.respondedAtUtc ?? input.now ?? new Date(),
      now: input.now ?? new Date(),
    });
  }

  private ensureSessionBelongsHere(session: RecordingSession): Result<void> {
    if (session.scope !== RecordingScope.Call || session.scopeId !== this.state.id) {
      return Result.fail(makeError('Call.Recording.SessionMismatch', 'Session does not belong to this call.'));
    }
    return Result.okVoid();
  }

  startRecording(input: {
    actorUserId: string;
    session: RecordingSession;
    policyAllows: boolean;
    now?: Date;
    captureMode?: RecordingCaptureMode;
    maxDurationSeconds?: number | null;
  }): Result<RecordingSession> {
    if (!this.isParticipant(input.actorUserId)) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const belongs = this.ensureSessionBelongsHere(input.session);
    if (!belongs.isSuccess) return belongs;
    const result = input.session.start({
      policyAllows: input.policyAllows,
      now: input.now ?? new Date(),
      ...(input.captureMode ? { captureMode: input.captureMode } : {}),
      maxDurationSeconds: input.maxDurationSeconds ?? null,
    });
    if (!result.isSuccess) return result;
    return Result.ok(input.session);
  }

  stopRecording(input: { actorUserId: string; session: RecordingSession; now?: Date; reason?: RecordingStopReason }): Result<RecordingSession> {
    if (!this.isParticipant(input.actorUserId)) {
      return Result.fail(makeError('Call.NotParticipant', 'User is not a participant of this call.'));
    }
    const belongs = this.ensureSessionBelongsHere(input.session);
    if (!belongs.isSuccess) return belongs;
    const result = input.session.stop(input.now, input.reason);
    if (!result.isSuccess) return result;
    return Result.ok(input.session);
  }

  /**
   * Stopping -> Processing, disparado por attach-call-recording.ts al recibir
   * el fileId. Sin chequeo de actor propio — el caller ya valida "es quien
   * pidio la grabacion" antes de llegar aca (mas estricto que meetings, que
   * acepta cualquier Host/Cohost).
   */
  beginProcessingRecording(input: { session: RecordingSession; recordingFileId?: string }): Result<RecordingSession> {
    const belongs = this.ensureSessionBelongsHere(input.session);
    if (!belongs.isSuccess) return belongs;
    const result = input.session.beginProcessing(input.recordingFileId);
    if (!result.isSuccess) return result;
    return Result.ok(input.session);
  }

  /** Sin chequeo de actor — se dispara tanto por un participante como por el sistema (transcript worker, Fase Backend 4). */
  failRecording(input: { session: RecordingSession; reason: string; now?: Date }): Result<RecordingSession> {
    const belongs = this.ensureSessionBelongsHere(input.session);
    if (!belongs.isSuccess) return belongs;
    const result = input.session.fail({ reason: input.reason, now: input.now ?? new Date() });
    if (!result.isSuccess) return result;
    return Result.ok(input.session);
  }

  /** System-triggered (transcript worker confirma Ready) — sin chequeo de actor. */
  /** F7 (T-34): el archivo de la grabacion ya esta Available en CloudStorage — sin chequeo de actor (sistema). */
  markRecordingReady(input: { session: RecordingSession; now?: Date }): Result<RecordingSession> {
    const belongs = this.ensureSessionBelongsHere(input.session);
    if (!belongs.isSuccess) return belongs;
    const result = input.session.markReady({ now: input.now ?? new Date() });
    if (!result.isSuccess) return result;
    return Result.ok(input.session);
  }

  toSnapshot(): CallSnapshot {
    return this.state;
  }

  get id(): string {
    return this.state.id;
  }
  get tenantId(): string {
    return this.state.tenantId;
  }
  get status(): CallStatus {
    return this.state.status;
  }
  get callerUserId(): string {
    return this.state.callerUserId;
  }
  get calleeUserId(): string {
    return this.state.calleeUserId;
  }

  isParticipant(userId: string): boolean {
    return this.state.callerUserId === userId || this.state.calleeUserId === userId;
  }

  getPeerUserId(userId: string): string | null {
    if (userId === this.state.callerUserId) return this.state.calleeUserId;
    if (userId === this.state.calleeUserId) return this.state.callerUserId;
    return null;
  }
}

/**
 * Segundos que cuentan en los minutos de video del mes: toda la llamada si nació en video, desde que se encendió
 * la cámara si pasó de audio a video, y nada si fue solo de audio.
 */
export function videoSecondsOf(snapshot: CallSnapshot): number {
  const duration = snapshot.durationSeconds ?? 0;
  if (snapshot.kind !== CallKind.Video || duration <= 0) return 0;
  if (!snapshot.videoStartedAtUtc) return duration;
  const start = snapshot.startedAtUtc ?? snapshot.acceptedAtUtc ?? snapshot.ringingAtUtc;
  const audioSeconds = Math.max(0, Math.floor((snapshot.videoStartedAtUtc.getTime() - start.getTime()) / 1000));
  return Math.max(0, duration - audioSeconds);
}
