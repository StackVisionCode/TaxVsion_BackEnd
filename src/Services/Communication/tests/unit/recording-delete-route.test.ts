import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { describe, expect, it, vi } from 'vitest';
import { randomUUID } from 'node:crypto';
import { registerRecordingRoutes } from '../../src/api/http/routes/recordings.route.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import {
  RecordingCaptureMode,
  RecordingScope,
  RecordingSessionState,
} from '../../src/domain/recording/recording-session-state.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';
import {
  InMemoryRecordingSessionRepository,
  F7_SNAPSHOT_DEFAULTS,
} from '../helpers/fake-recording-session-repository.js';

const u = () => randomUUID();

// CG-07 (D-14): DELETE de una grabación, solo administrador de la oficina o communication.settings.manage.
describe('DELETE /communication/{meetings|calls}/:id/recordings/:recordingId', () => {
  async function del(input: {
    actorType: string;
    permissions?: string[];
    legalHeld?: boolean;
    segment?: 'meetings' | 'calls';
  }) {
    const tenantId = u();
    const scopeId = u();
    const fileId = u();
    const principal: AuthenticatedPrincipal = {
      userId: u(),
      tenantId,
      actorType: input.actorType,
      permissions: [],
      permissionVersion: 1,
      sessionId: undefined,
      jti: undefined,
      raw: {},
    };
    const segment = input.segment ?? 'meetings';
    const session = RecordingSession.rehydrate({
      id: u(),
      tenantId,
      scope: segment === 'meetings' ? RecordingScope.Meeting : RecordingScope.Call,
      scopeId,
      state: RecordingSessionState.Ready,
      requestedByUserId: u(),
      requestedAtUtc: new Date(),
      startedAtUtc: new Date(),
      stoppedAtUtc: new Date(),
      recordingFileId: fileId,
      durationSeconds: 60,
      failureReason: null,
      ...F7_SNAPSHOT_DEFAULTS,
      captureMode: RecordingCaptureMode.Client,
      readyAtUtc: new Date(),
    });
    const recordingSessions = new InMemoryRecordingSessionRepository();
    await recordingSessions.save(session);
    const requestDeletion = vi.fn(async () => undefined);
    const container = {
      userPermissions: createFakeProjectionRepository([
        fakeSnapshot({
          userId: principal.userId,
          permissions: input.permissions ?? [],
          actorType: input.actorType,
        }),
      ]),
      recordingSessions,
      meetings: { findById: async () => null, save: async () => undefined },
      calls: { findById: async () => null, save: async () => undefined },
      transcripts: { findByRecordingSession: async () => null, findByScope: async () => null },
      fileDeletion: { requestDeletion },
      cloudStorageMetadata: {
        getMetadata: async (_t: string, id: string) => ({
          fileId: id,
          sizeBytes: 1,
          mimeType: null,
          originalName: null,
          status: 'Available',
          legalHeld: input.legalHeld ?? false,
        }),
      },
    } as unknown as AppContainer;
    const app = Fastify();
    app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
      request.principal = principal;
    });
    await registerRecordingRoutes(app, container);
    await app.ready();
    const response = await app.inject({
      method: 'DELETE',
      url: `/communication/${segment}/${scopeId}/recordings/${session.id}`,
    });
    await app.close();
    return { response, requestDeletion };
  }

  it('the office administrator deletes the recording', async () => {
    const { response, requestDeletion } = await del({ actorType: 'TenantAdmin' });
    expect(response.statusCode).toBe(204);
    expect(requestDeletion).toHaveBeenCalledTimes(1);
  });

  it('an employee with communication.settings.manage deletes a call recording', async () => {
    const { response } = await del({
      actorType: 'TenantEmployee',
      permissions: ['communication.settings.manage'],
      segment: 'calls',
    });
    expect(response.statusCode).toBe(204);
  });

  it('an employee without the permission gets 403 and nothing is deleted', async () => {
    const { response, requestDeletion } = await del({ actorType: 'TenantEmployee' });
    expect(response.statusCode).toBe(403);
    expect(requestDeletion).not.toHaveBeenCalled();
  });

  it('a portal client gets 403', async () => {
    const { response } = await del({
      actorType: 'CustomerPortal',
      permissions: ['communication.settings.manage'],
    });
    expect(response.statusCode).toBe(403);
  });

  it('a legal hold answers 409 with a clear code', async () => {
    const { response, requestDeletion } = await del({ actorType: 'TenantAdmin', legalHeld: true });
    expect(response.statusCode).toBe(409);
    expect(response.json().code).toBe('Recording.LegalHold');
    expect(requestDeletion).not.toHaveBeenCalled();
  });
});
