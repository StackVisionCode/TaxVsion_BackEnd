import type { EffectiveSettingsResolver } from '../ports/effective-settings-resolver.js';
import { reserveRecordingMinutes, type RecordingQuotas } from './recording-lifecycle.js';
import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../../domain/shared/result.js';
import { RecordingScope } from '../../domain/recording/recording-session-state.js';
import type { MeetingRepository } from '../ports/meeting-repository.js';
import { RecordingSequenceTakenError, type RecordingSessionRepository } from '../ports/recording-repository.js';
import type { IdempotencyStore } from '../ports/idempotency-store.js';
import type { StorageSpaceReader } from '../ports/storage-space-reader.js';
import { checkRecordingSpace, type RecordingSpace } from '../services/recording-storage-space.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import {
  MeetingEventTypes,
  type MeetingRecordingConsentRequestedEvent,
} from '../../contracts/events/meeting-events.js';
import {
  MeetingSocketEvents,
  type MeetingRecordingConsentRequestedDto,
} from '../../contracts/socket/meeting-socket-events.js';

/**
 * Socket trigger: `meeting.recording.start_request` — pese al nombre del
 * evento socket ("start_request"), esto NO arranca la grabacion todavia,
 * solo abre el ciclo de consentimiento (Meeting.requestRecording, Idle ->
 * Requesting). El arranque real (Recording) lo hace start-meeting-recording.ts,
 * disparado automaticamente cuando la policy se satisface.
 */
export interface RequestMeetingRecordingCommand {
  readonly tenantId: string;
  readonly correlationId: string;
  readonly clientKey: string;
  readonly meetingId: string;
  readonly actorUserId: string;
}

export interface RequestMeetingRecordingResult extends RecordingSpace {
  readonly meetingId: string;
  readonly participantUserIds: readonly string[];
  readonly requestedAtUtc: string;
}

export interface RequestMeetingRecordingDeps {
  /** F7 (INV-12 H-3): plan y oficina deciden si se puede grabar; sin resolver (tests viejos) no se gatea. */
  readonly effectiveSettings?: Pick<EffectiveSettingsResolver, 'resolve'> | undefined;
  readonly meetings: MeetingRepository;
  readonly recordingSessions: RecordingSessionRepository;
  readonly idempotency: IdempotencyStore;
  readonly publisher: IntegrationEventPublisher;
  readonly emitter: RealtimeEmitter;
  /** COM-009: el tope por grabación se reserva al pedirla. */
  readonly quotas?: RecordingQuotas | undefined;
  readonly storageSpace?: StorageSpaceReader | undefined;
}

export async function requestMeetingRecording(
  command: RequestMeetingRecordingCommand,
  deps: RequestMeetingRecordingDeps,
): Promise<Result<RequestMeetingRecordingResult>> {
  const reservation = await deps.idempotency.tryReserve<RequestMeetingRecordingResult>({
    tenantId: command.tenantId,
    userId: command.actorUserId,
    scope: 'meeting.recording.request',
    clientKey: command.clientKey,
    ttlSeconds: 60,
  });
  if (reservation.status === 'replay') return Result.ok(reservation.payload);

  const release = () =>
    deps.idempotency.release({
      tenantId: command.tenantId,
      userId: command.actorUserId,
      scope: 'meeting.recording.request',
      clientKey: command.clientKey,
      token: reservation.token,
    });

  const meeting = await deps.meetings.findById(command.tenantId, command.meetingId);
  if (!meeting) {
    await release();
    return Result.fail(makeError('Meeting.NotFound', 'Meeting not found.'));
  }

  // CG-03: sin resolver (tests viejos) rige el default, encendido.
  let transcriptEnabled = true;
  if (deps.effectiveSettings) {
    const effective = await deps.effectiveSettings.resolve(command.tenantId);
    transcriptEnabled = effective.recording.meetingTranscriptEnabled;
    if (!effective.recording.enabled) {
      await release();
      return Result.fail(makeError('Plan.RecordingDisabled', "Recording isn't included in this office's plan."));
    }
    // D-30: toda reunion grabada usa SFU; una reunion mesh (1:1) no migra en vivo.
    if (effective.recording.serverSide && meeting.strategy === 'Mesh') {
      await release();
      return Result.fail(makeError('Meeting.RecordingRequiresSfu', 'This meeting cannot be recorded. Start a new meeting to record.'));
    }
  }

  const latestSession = await deps.recordingSessions.findLatestByScope(
    command.tenantId,
    RecordingScope.Meeting,
    command.meetingId,
  );

  const requestResult = meeting.requestRecording({ actorUserId: command.actorUserId, latestSession });
  if (!requestResult.isSuccess) {
    await release();
    return Result.fail(requestResult.error);
  }
  const session = requestResult.value.session;
  const space = await checkRecordingSpace(deps, command.tenantId);
  if (!space.isSuccess) {
    await release();
    return Result.fail(space.error);
  }
  const quota = await reserveRecordingMinutes(deps, session);
  if (!quota.isSuccess) {
    await release();
    return Result.fail(quota.error);
  }
  try {
    await deps.recordingSessions.save(session);
  } catch (err) {
    if (!(err instanceof RecordingSequenceTakenError)) throw err;
    await deps.quotas?.releaseRecording({ tenantId: command.tenantId, sessionId: session.id });
    await release();
    return Result.fail(makeError('Meeting.Recording.InProgress', 'This meeting is already being recorded.'));
  }

  const requestedAtUtc = requestResult.value.session.toSnapshot().requestedAtUtc.toISOString();

  const event: MeetingRecordingConsentRequestedEvent = {
    eventId: randomUUID(),
    eventType: MeetingEventTypes.RecordingConsentRequested,
    tenantId: command.tenantId,
    correlationId: command.correlationId,
    occurredOnUtc: requestedAtUtc,
    meetingId: command.meetingId,
    requestedByUserId: command.actorUserId,
    participants: requestResult.value.participantUserIds,
    requestedAtUtc,
  };
  await deps.publisher.enqueue(event);

  const dto: MeetingRecordingConsentRequestedDto = {
    meetingId: command.meetingId,
    requestedByUserId: command.actorUserId,
    requestedAtUtc,
    transcriptEnabled,
  };
  deps.emitter.emitToMeeting({
    tenantId: command.tenantId,
    meetingId: command.meetingId,
    event: MeetingSocketEvents.RecordingConsentRequested,
    envelope: {
      eventId: randomUUID(),
      correlationId: command.correlationId,
      emittedAtUtc: new Date().toISOString(),
      payload: dto,
    },
  });

  const result: RequestMeetingRecordingResult = {
    meetingId: command.meetingId,
    participantUserIds: requestResult.value.participantUserIds,
    requestedAtUtc,
    ...space.value,
  };
  await deps.idempotency.commit({
    tenantId: command.tenantId,
    userId: command.actorUserId,
    scope: 'meeting.recording.request',
    clientKey: command.clientKey,
    payload: result,
    token: reservation.token,
  });
  return Result.ok(result);
}
