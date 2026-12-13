import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import {
  RecordingCaptureMode,
  RecordingScope,
  RecordingSessionState,
} from '../../src/domain/recording/recording-session-state.js';
import { TranscriptArtifact } from '../../src/domain/recording/transcript-artifact.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type { TranscriptArtifactRepository } from '../../src/application/ports/transcript-artifact-repository.js';
import type { CloudStorageFileMetadata } from '../../src/application/ports/cloudstorage-metadata-client.js';
import { deleteRecording } from '../../src/application/use-cases/delete-recording.js';
import {
  InMemoryRecordingSessionRepository,
  F7_SNAPSHOT_DEFAULTS,
} from '../helpers/fake-recording-session-repository.js';
import { buildMeetingRuntime } from '../helpers/fake-meeting-runtime.js';

const u = () => randomUUID();

class InMemoryTranscripts implements TranscriptArtifactRepository {
  readonly items: TranscriptArtifact[] = [];
  async save(artifact: TranscriptArtifact): Promise<void> {
    if (!this.items.includes(artifact)) this.items.push(artifact);
  }
  async findByScope(_t: string, scope: string, scopeId: string): Promise<TranscriptArtifact | null> {
    return (
      this.items.find((a) => a.toSnapshot().scope === scope && a.toSnapshot().scopeId === scopeId) ?? null
    );
  }
  async findByRecordingSession(_t: string, id: string): Promise<TranscriptArtifact | null> {
    return this.items.find((a) => a.toSnapshot().recordingSessionId === id) ?? null;
  }
  async delete(_t: string, id: string): Promise<void> {
    const i = this.items.findIndex((a) => a.toSnapshot().id === id);
    if (i >= 0) this.items.splice(i, 1);
  }
}

/** Grabación de reunión lista, con dos pistas de audio y su transcript. */
async function setup(options: { state?: RecordingSessionState } = {}) {
  const runtime = buildMeetingRuntime();
  const tenantId = u();
  const host = { userId: u(), displayName: 'Host' };
  const meeting = Meeting.schedule({ tenantId, title: 'Review', host, requireWaitingRoom: false });
  if (!meeting.isSuccess) throw new Error(meeting.error.message);
  runtime.repository.meetings.set(meeting.value.id, meeting.value);
  const composedFileId = u();
  const trackFileIds = [u(), u()];
  const session = RecordingSession.rehydrate({
    id: u(),
    tenantId,
    scope: RecordingScope.Meeting,
    scopeId: meeting.value.id,
    state: options.state ?? RecordingSessionState.Ready,
    requestedByUserId: host.userId,
    requestedAtUtc: new Date(),
    startedAtUtc: new Date(),
    stoppedAtUtc: new Date(),
    recordingFileId: composedFileId,
    durationSeconds: 600,
    failureReason: null,
    ...F7_SNAPSHOT_DEFAULTS,
    captureMode: RecordingCaptureMode.Server,
    composedFileId,
    tracksManifest: {
      videoTrackCount: 0,
      audioTracks: trackFileIds.map((fileId) => ({
        trackId: u(),
        userId: host.userId,
        fileId,
        source: 'camera' as const,
        startOffsetMs: 0,
        durationMs: 1000,
      })),
    },
    readyAtUtc: new Date(),
    sequence: 1,
  });
  const recordingSessions = new InMemoryRecordingSessionRepository();
  await recordingSessions.save(session);
  const transcripts = new InMemoryTranscripts();
  const transcript = TranscriptArtifact.start({
    tenantId,
    scope: 'Meeting',
    scopeId: meeting.value.id,
    recordingSessionId: session.id,
  });
  const txtFileId = u();
  const jsonFileId = u();
  transcript.complete({
    txtFileId,
    jsonFileId,
    language: 'en',
    model: 'small',
    vad: true,
    durationSeconds: 600,
    wordCount: 100,
    segmentCount: 10,
    speakerCount: 1,
    realtimeFactor: 1,
  } as never);
  await transcripts.save(transcript);

  const requestDeletion = vi.fn(async () => undefined);
  const held = new Set<string>();
  const getMetadata = vi.fn(
    async (_tenantId: string, fileId: string): Promise<CloudStorageFileMetadata | null> => ({
      fileId,
      sizeBytes: 10,
      mimeType: null,
      originalName: null,
      status: 'Available',
      legalHeld: held.has(fileId),
    }),
  );
  const deps = {
    ...runtime.deps,
    meetingEvents: runtime.meetingEvents,
    recordingSessions,
    calls: { findById: async () => null } as unknown as CallRepository,
    transcripts,
    fileDeletion: { requestDeletion },
    cloudStorageMetadata: { getMetadata },
  };
  const actorUserId = u();
  const input = {
    tenantId,
    actorUserId,
    scope: RecordingScope.Meeting,
    scopeId: meeting.value.id,
    recordingId: session.id,
    correlationId: u(),
  };
  return {
    deps,
    input,
    runtime,
    recordingSessions,
    transcripts,
    requestDeletion,
    held,
    files: { composedFileId, trackFileIds, txtFileId, jsonFileId },
  };
}

// CG-07 (D-14): borrado manual de una grabación, con su transcript y sus pistas.
describe('deleteRecording (CG-07)', () => {
  it('asks CloudStorage to delete the video, the tracks and the transcript, and records who did it', async () => {
    const { deps, input, recordingSessions, transcripts, requestDeletion, runtime, files } = await setup();

    const result = await deleteRecording(input, deps);

    expect(result.isSuccess).toBe(true);
    expect(requestDeletion).toHaveBeenCalledTimes(1);
    const sent = (
      requestDeletion.mock.calls[0] as unknown as [
        { reason: string; files: { fileId: string; folderType: string }[] },
      ]
    )[0];
    expect(sent.reason).toBe('manual');
    expect(sent.files.map((f) => [f.fileId, f.folderType]).sort()).toEqual(
      [
        [files.composedFileId, 'Recordings'],
        [files.trackFileIds[0], 'RecordingTracks'],
        [files.trackFileIds[1], 'RecordingTracks'],
        [files.txtFileId, 'Transcripts'],
        [files.jsonFileId, 'Transcripts'],
      ].sort(),
    );
    expect(
      (await recordingSessions.findById(input.tenantId, input.recordingId))?.toSnapshot().purgedAtUtc,
    ).not.toBeNull();
    expect(transcripts.items).toHaveLength(0);
    const logged = runtime.meetingEvents.entries.find((e) => e.type === 'recording.deleted');
    expect(logged).toMatchObject({ actorUserId: input.actorUserId, scopeId: input.scopeId });
  });

  it('a legal hold on any of its files blocks it and deletes nothing', async () => {
    const { deps, input, recordingSessions, transcripts, requestDeletion, held, files } = await setup();
    held.add(files.txtFileId);

    const result = await deleteRecording(input, deps);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Recording.LegalHold');
    expect(requestDeletion).not.toHaveBeenCalled();
    expect(
      (await recordingSessions.findById(input.tenantId, input.recordingId))?.toSnapshot().purgedAtUtc,
    ).toBeNull();
    expect(transcripts.items).toHaveLength(1);
  });

  it('a recording still in progress cannot be deleted', async () => {
    const { deps, input, requestDeletion } = await setup({ state: RecordingSessionState.Recording });

    const result = await deleteRecording(input, deps);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Recording.NotFinished');
    expect(requestDeletion).not.toHaveBeenCalled();
  });

  it('a recording of another meeting is not found', async () => {
    const { deps, input } = await setup();

    const result = await deleteRecording({ ...input, scopeId: u() }, deps);

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Recording.NotFound');
  });
});
