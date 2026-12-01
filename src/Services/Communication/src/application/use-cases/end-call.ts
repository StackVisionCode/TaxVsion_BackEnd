import { stopRecordingOnEnd, type RecordingLifecycleOptionalDeps } from './recording-lifecycle.js';
import type { RecordingSessionRepository } from '../ports/recording-repository.js';
import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../../domain/shared/result.js';
import type { CallRepository } from '../ports/call-repository.js';
import type { ConversationRepository } from '../ports/conversation-repository.js';
import type { IdempotencyStore } from '../ports/idempotency-store.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { CallUsageMeter } from '../ports/call-usage-repository.js';
import { CallEventTypes, type CallEndedEvent } from '../../contracts/events/call-events.js';
import type { CallStateDto } from '../../contracts/socket/call-socket-events.js';
import { videoSecondsOf, type CallEndReason } from '../../domain/calls/call.js';
import { appendCallSystemMessage, callSystemMessageBody } from './append-call-system-message.js';
import type { CommunicationQuotas } from '../services/communication-quotas.js';
import type { RecordingQuotas } from './recording-lifecycle.js';

/**
 * Comando: terminar una llamada activa. Solo caller o callee. Emite
 * CallEnded al bus para que Analytics y Notification lo consuman.
 */

export interface EndCallCommand {
  readonly tenantId: string;
  readonly correlationId: string;
  readonly clientKey: string;
  readonly callId: string;
  readonly actorUserId: string;
  readonly reason?: CallEndReason;
}

export interface EndCallResult {
  readonly state: CallStateDto;
}

export interface EndCallDeps extends RecordingLifecycleOptionalDeps {
  /** F7: grabacion activa se corta al terminar la llamada (CallEnded). */
  readonly recordingSessions?: RecordingSessionRepository | undefined;
  readonly calls: CallRepository;
  readonly conversations: ConversationRepository;
  readonly idempotency: IdempotencyStore;
  readonly publisher: IntegrationEventPublisher;
  readonly emitter: RealtimeEmitter;
  /** F4: minutos consumidos por oficina y mes (maxMonthlyMinutes). */
  readonly callUsage?: CallUsageMeter | undefined;
  /** PB-07: fin de la llamada → libera el hueco y confirma los minutos reales del libro. */
  readonly quotas?: (RecordingQuotas & Pick<CommunicationQuotas, 'settleCall'>) | undefined;
}

export async function endCall(
  command: EndCallCommand,
  deps: EndCallDeps,
): Promise<Result<EndCallResult>> {
  const reservation = await deps.idempotency.tryReserve<EndCallResult>({
    tenantId: command.tenantId,
    userId: command.actorUserId,
    scope: 'call.end',
    clientKey: command.clientKey,
    ttlSeconds: 60,
  });
  if (reservation.status === 'replay') return Result.ok(reservation.payload);

  const call = await deps.calls.findById(command.tenantId, command.callId);
  if (!call) {
    await deps.idempotency.release({
      tenantId: command.tenantId,
      userId: command.actorUserId,
      scope: 'call.end',
      clientKey: command.clientKey,
      token: reservation.token,
    });
    return Result.fail(makeError('Call.NotFound', 'Call not found.'));
  }

  const now = new Date();
  const endResult = command.reason
    ? call.end({ byUserId: command.actorUserId, reason: command.reason, now })
    : call.end({ byUserId: command.actorUserId, now });
  if (!endResult.isSuccess) {
    await deps.idempotency.release({
      tenantId: command.tenantId,
      userId: command.actorUserId,
      scope: 'call.end',
      clientKey: command.clientKey,
      token: reservation.token,
    });
    return Result.fail(endResult.error);
  }

  await deps.calls.save(call);
  const snapshot = call.toSnapshot();
  await stopRecordingOnEnd(deps, {
    tenantId: command.tenantId,
    scope: 'Call',
    scopeId: command.callId,
    reason: 'CallEnded',
    correlationId: command.correlationId,
  });

  const endedEvent: CallEndedEvent = {
    eventId: randomUUID(),
    eventType: CallEventTypes.Ended,
    tenantId: command.tenantId,
    correlationId: command.correlationId,
    occurredOnUtc: (snapshot.endedAtUtc ?? now).toISOString(),
    callId: snapshot.id,
    callerUserId: snapshot.callerUserId,
    calleeUserId: snapshot.calleeUserId,
    kind: snapshot.kind,
    endReason: snapshot.endReason ?? 'Hangup',
    durationSeconds: snapshot.durationSeconds ?? 0,
    endedAtUtc: (snapshot.endedAtUtc ?? now).toISOString(),
    recordingFileId: snapshot.recordingFileId,
  };
  await deps.publisher.enqueue(endedEvent);
  await deps.callUsage
    ?.addSeconds({ tenantId: command.tenantId, at: now, seconds: videoSecondsOf(snapshot) })
    .catch(() => undefined);
  await deps.quotas?.settleCall({ tenantId: command.tenantId, callId: snapshot.id, videoSeconds: videoSecondsOf(snapshot) });

  // Registrar en el historial del chat (estilo WhatsApp): "Call · 2:34" / "Video call · 2:34". Solo llega
  // acá si la llamada fue contestada (el guard del dominio exige Accepted/Active para end) → siempre es una
  // llamada COMPLETADA, no perdida. Best-effort: no rompe el fin de la llamada si falla.
  if (snapshot.conversationId) {
    await appendCallSystemMessage(
      {
        tenantId: command.tenantId,
        conversationId: snapshot.conversationId,
        body: callSystemMessageBody({
          status: 'Ended',
          kind: snapshot.kind,
          durationSeconds: snapshot.durationSeconds,
        }),
        now,
      },
      deps,
    ).catch(() => undefined);
  }

  const result: EndCallResult = {
    state: {
      callId: snapshot.id,
      status: snapshot.status,
      endReason: snapshot.endReason,
      durationSeconds: snapshot.durationSeconds,
      updatedAtUtc: snapshot.updatedAtUtc.toISOString(),
    },
  };
  await deps.idempotency.commit({
    tenantId: command.tenantId,
    userId: command.actorUserId,
    scope: 'call.end',
    clientKey: command.clientKey,
    payload: result,
    token: reservation.token,
  });
  return Result.ok(result);
}
