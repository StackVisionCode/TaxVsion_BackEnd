import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { registerAdminRecordingOperationsRoutes } from '../../src/api/http/routes/admin-recording-operations.route.js';
import { configurePlatformBypass } from '../../src/domain/shared/permissions.js';
import type { RecordingOperationsReader } from '../../src/application/ports/recording-operations-reader.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';

const u = () => randomUUID();
const BASE = '/communication/admin/operations';

const empty = { total: 3, items: [] };
const reader: RecordingOperationsReader = {
  listComposingBefore: async () => empty,
  listFailedRecordings: async () => empty,
  listTracksUnpurgedBefore: async () => empty,
  recordingBytesByTenant: async () => empty,
  listFailedTranscripts: async () => empty,
  transcriptBacklog: async () => ({ processing: 0, oldestProcessingSinceUtc: null }),
};

async function get(url: string, permissions: readonly string[] = ['platform.content.metadata.read']) {
  const principal: AuthenticatedPrincipal = {
    userId: u(),
    tenantId: u(),
    actorType: 'PlatformAdmin',
    permissions: [],
    permissionVersion: 1,
    sessionId: undefined,
    jti: undefined,
    raw: {},
  };
  const record = vi.fn(async () => undefined);
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({ userId: principal.userId, permissions: [...permissions], actorType: 'PlatformAdmin' }),
    ]),
    recordingOperations: reader,
    transcriptQueue: { inspect: async () => null },
    effectiveSettings: { platform: async () => ({ recordingTracksRetentionDays: 7 }) },
    operatorAudit: { record },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  await registerAdminRecordingOperationsRoutes(app, container);
  await app.ready();
  const response = await app.inject({ method: 'GET', url, remoteAddress: '198.51.100.7' });
  await app.close();
  return { response, record, principal };
}

beforeEach(() => {
  configurePlatformBypass({ current: async () => 'Enforce', recordWouldDeny: () => undefined });
});

afterEach(() => {
  configurePlatformBypass(undefined);
});

describe('operations lists of the console are recorded as operator reads', () => {
  it.each([
    ['recordings/stuck', 'communication.operations_stuck_recordings_listed'],
    ['recordings/failed', 'communication.operations_failed_recordings_listed'],
    ['recordings/unpurged-tracks', 'communication.operations_unpurged_tracks_listed'],
    ['recordings/bytes-by-tenant', 'communication.operations_recording_bytes_listed'],
    ['transcripts/failed', 'communication.operations_failed_transcripts_listed'],
  ])('GET %s is a sensitive read with the office filter and the count only', async (path, action) => {
    const tenantId = u();
    const { response, record, principal } = await get(`${BASE}/${path}?tenantId=${tenantId}`);

    expect(response.statusCode).toBe(200);
    expect(record).toHaveBeenCalledTimes(1);
    expect(record).toHaveBeenCalledWith(
      expect.objectContaining({ userId: principal.userId, ip: '198.51.100.7' }),
      {
        action,
        resourceType: 'CommunicationOperations',
        resourceId: path,
        targetTenantId: tenantId,
        isSensitiveRead: true,
        after: { total: 3 },
      },
    );
  });

  it('the transcript queue status is recorded without an office', async () => {
    const { response, record } = await get(`${BASE}/transcripts/queue`);

    expect(response.statusCode).toBe(200);
    expect(record).toHaveBeenCalledWith(expect.anything(), {
      action: 'communication.operations_transcript_queue_read',
      resourceType: 'CommunicationOperations',
      resourceId: 'transcripts/queue',
      targetTenantId: null,
      isSensitiveRead: true,
    });
  });

  it('a denied caller leaves no read record', async () => {
    const { response, record } = await get(`${BASE}/recordings/failed`, []);

    expect(response.statusCode).toBe(403);
    expect(record).not.toHaveBeenCalled();
  });
});
