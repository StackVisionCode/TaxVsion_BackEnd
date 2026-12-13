import { Result, makeError } from '../../domain/shared/result.js';
import { logger } from '../../infrastructure/logger/logger.js';
import { MeetingEventScope, MeetingEventType } from '../../domain/meetings/meeting-event-log.js';
import { RecordingScope, isTerminalRecordingState } from '../../domain/recording/recording-session-state.js';
import type { MeetingRepository } from '../ports/meeting-repository.js';
import type { CallRepository } from '../ports/call-repository.js';
import type { RecordingSessionRepository } from '../ports/recording-repository.js';
import type { TranscriptArtifactRepository } from '../ports/transcript-artifact-repository.js';
import type { FileDeletionRequester, FileDeletionTarget } from '../ports/file-deletion-requester.js';
import type { CloudStorageMetadataClient } from '../ports/cloudstorage-metadata-client.js';
import { findRecordingTranscript } from '../services/recording-transcript-lookup.js';
import { recordMeetingEvent, type MeetingEventLogDeps } from './meeting-event-log-writer.js';

export interface DeleteRecordingDeps extends MeetingEventLogDeps {
  readonly meetings: Pick<MeetingRepository, 'findById' | 'save'>;
  readonly calls: Pick<CallRepository, 'findById' | 'save'>;
  readonly recordingSessions: Pick<RecordingSessionRepository, 'findById' | 'save'>;
  readonly transcripts: Pick<
    TranscriptArtifactRepository,
    'findByRecordingSession' | 'findByScope' | 'delete'
  >;
  readonly fileDeletion: FileDeletionRequester;
  readonly cloudStorageMetadata: Pick<CloudStorageMetadataClient, 'getMetadata'>;
}

export interface DeleteRecordingCommand {
  readonly tenantId: string;
  readonly actorUserId: string;
  readonly scope: RecordingScope;
  readonly scopeId: string;
  readonly recordingId: string;
  readonly correlationId: string;
  readonly now?: Date;
}

/**
 * CG-07 (D-14): borrado manual de una grabación de reunión o llamada. Pide a CloudStorage (mismo camino que la
 * purga) el video, las pistas y el transcript; con un legal hold sobre cualquiera de ellos no borra nada.
 */
export async function deleteRecording(
  command: DeleteRecordingCommand,
  deps: DeleteRecordingDeps,
): Promise<Result<void>> {
  const session = await deps.recordingSessions.findById(command.tenantId, command.recordingId);
  const s = session?.toSnapshot();
  if (!session || !s || s.scope !== command.scope || s.scopeId !== command.scopeId || s.purgedAtUtc) {
    return Result.fail(makeError('Recording.NotFound', 'Recording not found.'));
  }
  if (!isTerminalRecordingState(s.state)) {
    return Result.fail(
      makeError('Recording.NotFinished', 'The recording is still in progress. Try again when it finishes.'),
    );
  }

  const transcript = await findRecordingTranscript(deps.transcripts, session);
  const t = transcript?.toSnapshot();
  const files = new Map<string, FileDeletionTarget>();
  const add = (fileId: string | null | undefined, folderType: FileDeletionTarget['folderType']) => {
    if (fileId && !files.has(fileId))
      files.set(fileId, { fileId, ownerType: 'Communication', ownerId: s.scopeId, folderType });
  };
  add(s.recordingFileId, 'Recordings');
  add(s.composedFileId, 'Recordings');
  if (!s.tracksPurgedAtUtc)
    for (const track of s.tracksManifest?.audioTracks ?? []) add(track.fileId, 'RecordingTracks');
  add(t?.txtFileId, 'Transcripts');
  add(t?.jsonFileId, 'Transcripts');

  // El legal hold vive en CloudStorage: se pregunta antes; si no se puede saber, no se borra.
  try {
    for (const fileId of files.keys()) {
      const metadata = await deps.cloudStorageMetadata.getMetadata(command.tenantId, fileId);
      if (metadata?.legalHeld) {
        return Result.fail(
          makeError(
            'Recording.LegalHold',
            'This recording is under a legal hold and cannot be deleted while it lasts.',
          ),
        );
      }
    }
  } catch (err) {
    logger.warn({ err, recordingId: s.id }, 'recording delete: legal hold check failed');
    return Result.fail(
      makeError('Recording.StorageUnavailable', 'File storage is not available right now. Try again later.'),
    );
  }

  const now = command.now ?? new Date();
  await deps.fileDeletion.requestDeletion({
    tenantId: command.tenantId,
    sourceReferenceId: s.id,
    reason: 'manual',
    correlationId: command.correlationId,
    files: [...files.values()],
  });
  session.markPurged(now);
  await deps.recordingSessions.save(session);
  if (transcript && deps.transcripts.delete) await deps.transcripts.delete(command.tenantId, t?.id ?? '');

  const cleared = { recordingFileId: s.recordingFileId, transcriptFileId: t?.txtFileId ?? null };
  if (s.scope === RecordingScope.Meeting) {
    const meeting = await deps.meetings.findById(command.tenantId, s.scopeId);
    if (meeting) {
      meeting.clearRecordingFiles(cleared);
      await deps.meetings.save(meeting);
    }
  } else {
    const call = await deps.calls.findById(command.tenantId, s.scopeId);
    if (call) {
      call.clearRecordingFiles(cleared);
      await deps.calls.save(call);
    }
  }

  // Auditoría: quién y cuándo, en el registro de la reunión o llamada.
  await recordMeetingEvent(deps, {
    tenantId: command.tenantId,
    meetingId: s.scopeId,
    scope: s.scope === RecordingScope.Meeting ? MeetingEventScope.Meeting : MeetingEventScope.Call,
    type: MeetingEventType.RecordingDeleted,
    actorUserId: command.actorUserId,
    payload: { recordingId: s.id, sequence: s.sequence, files: files.size },
    correlationId: command.correlationId,
    at: now,
  });
  logger.info(
    { tenantId: command.tenantId, recordingId: s.id, actorUserId: command.actorUserId },
    'recording deleted by hand',
  );
  return Result.okVoid();
}
