import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { registerAdminSettingsRoutes } from '../../src/api/http/routes/admin-settings.route.js';
import { registerQuotaPolicyRoutes } from '../../src/api/http/routes/quota-policy.route.js';
import { CachedQuotaModeReader } from '../../src/application/services/cached-quota-mode-reader.js';
import { updatePlatformSettings } from '../../src/application/use-cases/platform-settings-use-cases.js';
import { recomposeRecording } from '../../src/application/use-cases/recording-lifecycle.js';
import { redeclareFileSources } from '../../src/application/use-cases/redeclare-file-sources.js';
import { updateTenantConstraints } from '../../src/application/use-cases/tenant-constraints-use-cases.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import {
  RecordingCaptureMode,
  RecordingScope,
  RecordingSessionState,
} from '../../src/domain/recording/recording-session-state.js';
import { makeError, Result } from '../../src/domain/shared/result.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import {
  F7_SNAPSHOT_DEFAULTS,
  InMemoryRecordingSessionRepository,
} from '../helpers/fake-recording-session-repository.js';
import { createFakeProjectionRepository } from '../helpers/fake-user-permissions-projection-repository.js';
import { InMemoryQuotaPolicyRepository } from '../helpers/in-memory-quota-policy-repository.js';

// Los casos de uso pesados se sustituyen: aquí solo importa lo que la ruta registra al terminar bien.
vi.mock('../../src/application/use-cases/platform-settings-use-cases.js', () => ({
  getPlatformSettings: vi.fn(),
  updatePlatformSettings: vi.fn(),
}));
vi.mock('../../src/application/use-cases/tenant-constraints-use-cases.js', () => ({
  getTenantConstraints: vi.fn(),
  updateTenantConstraints: vi.fn(),
}));
vi.mock('../../src/application/use-cases/recording-lifecycle.js', async (importActual) => ({
  ...(await importActual<Record<string, unknown>>()),
  recomposeRecording: vi.fn(),
}));
vi.mock('../../src/application/use-cases/redeclare-file-sources.js', async (importActual) => ({
  ...(await importActual<Record<string, unknown>>()),
  redeclareFileSources: vi.fn(),
}));

const u = () => randomUUID();
const OFFICE_IP = '203.0.113.77';

interface Recorded {
  readonly operator: { userId: string; ip?: string | null; correlationId?: string };
  readonly action: Record<string, unknown>;
}

function recording(tenantId: string, meetingId: string, sequence: number): RecordingSession {
  return RecordingSession.rehydrate({
    id: u(),
    tenantId,
    scope: RecordingScope.Meeting,
    scopeId: meetingId,
    state: RecordingSessionState.Failed,
    requestedByUserId: u(),
    requestedAtUtc: new Date(),
    startedAtUtc: new Date(),
    stoppedAtUtc: new Date(),
    recordingFileId: u(),
    durationSeconds: null,
    failureReason: 'CompositionTimeout',
    ...F7_SNAPSHOT_DEFAULTS,
    captureMode: RecordingCaptureMode.Server,
    sequence,
  });
}

async function harness(sessions: RecordingSession[] = []) {
  const principal: AuthenticatedPrincipal = {
    userId: u(),
    tenantId: '8f58a521-4c25-4d91-9f4e-7ad5df14c001',
    actorType: 'PlatformAdmin',
    permissions: [],
    permissionVersion: 1,
    sessionId: undefined,
    jti: undefined,
    raw: {},
  };
  const recordingSessions = new InMemoryRecordingSessionRepository();
  for (const s of sessions) await recordingSessions.save(s);
  const quotaPolicies = new InMemoryQuotaPolicyRepository();
  const records: Recorded[] = [];
  const container = {
    userPermissions: createFakeProjectionRepository([]),
    recordingSessions,
    quotaPolicies,
    quotaMode: new CachedQuotaModeReader(quotaPolicies),
    capture: {
      compositionStatus: async () => ({ status: 'working', recorder: { state: 'composing', trackCount: 3 } }),
    },
    effectiveSettings: {},
    // Toda oficina existe: el guard de oficina se prueba en platform-tenant-route-guard.test.ts.
    tenantTimeZones: { find: async (tenantId: string) => ({ tenantId }), save: async () => undefined },
    meetings: {},
    calls: {},
    publisher: { enqueue: vi.fn() },
    operatorAudit: {
      record: vi.fn(async (operator: Recorded['operator'], action: Recorded['action']) => {
        records.push({ operator, action });
      }),
    },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  await registerAdminSettingsRoutes(app, container);
  await registerQuotaPolicyRoutes(app, container);
  await app.ready();
  const inject = async (method: 'GET' | 'PUT' | 'POST', url: string, payload?: object) => {
    const response = await app.inject({
      method,
      url,
      remoteAddress: OFFICE_IP,
      ...(payload ? { payload } : {}),
    });
    return response;
  };
  return { app, inject, principal, records };
}

beforeEach(() => {
  vi.mocked(updatePlatformSettings).mockReset();
  vi.mocked(updateTenantConstraints).mockReset();
  vi.mocked(recomposeRecording).mockReset();
  vi.mocked(redeclareFileSources).mockReset();
});

describe('platform operator audit — admin routes', () => {
  it('recompose is audited with reason', async () => {
    const tenantId = u();
    const meetingId = u();
    const first = recording(tenantId, meetingId, 1);
    const latest = recording(tenantId, meetingId, 2);
    vi.mocked(recomposeRecording).mockResolvedValue(Result.okVoid());
    const { app, inject, principal, records } = await harness([first, latest]);

    const response = await inject('POST', `/communication/admin/recordings/Meeting/${meetingId}/recompose`, {
      reason: 'Office reported the video is missing',
    });
    await app.close();

    expect(response.statusCode).toBe(202);
    expect(records).toHaveLength(1);
    expect(records[0]?.operator).toMatchObject({ userId: principal.userId, ip: OFFICE_IP });
    expect(records[0]?.action).toEqual({
      action: 'communication.recording_recomposed',
      resourceType: 'RecordingSession',
      resourceId: latest.id,
      targetTenantId: tenantId,
      reason: 'Office reported the video is missing',
      after: { scope: 'Meeting', scopeId: meetingId, sequence: 2 },
    });
  });

  it('recompose of a given sequence records that recording', async () => {
    const tenantId = u();
    const meetingId = u();
    const first = recording(tenantId, meetingId, 1);
    vi.mocked(recomposeRecording).mockResolvedValue(Result.okVoid());
    const { app, inject, records } = await harness([first, recording(tenantId, meetingId, 2)]);

    const response = await inject(
      'POST',
      `/communication/admin/recordings/Meeting/${meetingId}/recompose?sequence=1`,
    );
    await app.close();

    expect(response.statusCode).toBe(202);
    expect(records[0]?.action).toMatchObject({ resourceId: first.id, reason: null, after: { sequence: 1 } });
  });

  it('a failed recompose records nothing', async () => {
    const tenantId = u();
    const meetingId = u();
    vi.mocked(recomposeRecording).mockResolvedValue(
      Result.fail(makeError('Recording.NotRecomposable', 'no')),
    );
    const { app, inject, records } = await harness([recording(tenantId, meetingId, 1)]);

    const response = await inject('POST', `/communication/admin/recordings/Meeting/${meetingId}/recompose`);
    await app.close();

    expect(response.statusCode).toBe(409);
    expect(records).toEqual([]);
  });

  it('quota policy change is audited', async () => {
    const { app, inject, principal, records } = await harness();

    const response = await inject('PUT', '/communication/admin/quota-policy', {
      mode: 'Enforce',
      reason: 'Plans are live for every office',
    });
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(records).toHaveLength(1);
    expect(records[0]?.operator).toMatchObject({ userId: principal.userId, ip: OFFICE_IP });
    expect(records[0]?.action).toEqual({
      action: 'communication.quota_policy_changed',
      resourceType: 'CommunicationQuotaPolicy',
      resourceId: 'global',
      reason: 'Plans are live for every office',
      before: { mode: 'Measure' },
      after: { mode: 'Enforce' },
    });
  });

  it('quota policy change of one key records that key', async () => {
    const { app, inject, records } = await harness();

    const response = await inject('PUT', '/communication/admin/quota-policy', {
      mode: 'Measure',
      reason: 'Measure recordings for a month',
      key: 'communication.recording_minutes_per_period',
    });
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toMatchObject({
      resourceId: 'communication.recording_minutes_per_period',
      before: { key: 'communication.recording_minutes_per_period', mode: 'Enforce' },
      after: { key: 'communication.recording_minutes_per_period', mode: 'Measure' },
    });
  });

  it('a rejected quota policy change records nothing', async () => {
    const { app, inject, records } = await harness();

    const response = await inject('PUT', '/communication/admin/quota-policy', {
      mode: 'Measure',
      reason: 'Same mode',
    });
    await app.close();

    expect(response.statusCode).toBe(409);
    expect(records).toEqual([]);
  });

  it('platform settings update records only the changed keys and does not return them', async () => {
    vi.mocked(updatePlatformSettings).mockResolvedValue(
      Result.ok({
        settings: {},
        technicalLimits: {},
        changes: [{ key: 'guestsAllowed', oldValue: 'true', newValue: 'false' }],
      } as never),
    );
    const { app, inject, records } = await harness();

    const response = await inject('PUT', '/communication/admin/platform-settings', { guestsAllowed: false });
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(response.json()).not.toHaveProperty('changes');
    expect(records[0]?.action).toEqual({
      action: 'communication.platform_settings_updated',
      resourceType: 'CommunicationPlatformSettings',
      resourceId: 'platform',
      before: { guestsAllowed: 'true' },
      after: { guestsAllowed: 'false' },
    });
  });

  it('platform settings without changes records nothing', async () => {
    vi.mocked(updatePlatformSettings).mockResolvedValue(
      Result.ok({ settings: {}, technicalLimits: {}, changes: [] } as never),
    );
    const { app, inject, records } = await harness();

    const response = await inject('PUT', '/communication/admin/platform-settings', { guestsAllowed: true });
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(records).toEqual([]);
  });

  it('tenant constraints update is audited with the office as target', async () => {
    const tenantId = u();
    vi.mocked(updateTenantConstraints).mockResolvedValue(
      Result.ok({
        constraints: {},
        ceilings: {},
        autoCorrected: [],
        changes: [{ key: 'maxMeetingParticipants', oldValue: null, newValue: '5' }],
      } as never),
    );
    const { app, inject, records } = await harness();

    const response = await inject('PUT', `/communication/admin/tenants/${tenantId}/constraints`, {
      maxMeetingParticipants: 5,
    });
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(response.json()).not.toHaveProperty('changes');
    expect(records[0]?.action).toEqual({
      action: 'communication.tenant_constraints_updated',
      resourceType: 'CommunicationTenantConstraints',
      resourceId: tenantId,
      targetTenantId: tenantId,
      before: { maxMeetingParticipants: null },
      after: { maxMeetingParticipants: '5' },
    });
  });

  it('file sources redeclaration is audited with counts, never ids', async () => {
    const tenantId = u();
    vi.mocked(redeclareFileSources).mockResolvedValue({ dryRun: false, scanned: 12, declared: 7 });
    const { app, inject, records } = await harness();

    const response = await inject(
      'POST',
      `/communication/admin/files/redeclare-sources?tenantId=${tenantId}&kind=chat&dryRun=false`,
      { reason: 'Backfill after the library launch' },
    );
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toEqual({
      action: 'communication.repair.file_sources_redeclared',
      resourceType: 'CommunicationFileSources',
      resourceId: tenantId,
      targetTenantId: tenantId,
      reason: 'Backfill after the library launch',
      after: { kind: 'chat', dryRun: false, scanned: 12, declared: 7 },
    });
  });

  it('recording diagnosis is a sensitive read with counts only', async () => {
    const tenantId = u();
    const meetingId = u();
    const { app, inject, records } = await harness([
      recording(tenantId, meetingId, 1),
      recording(tenantId, meetingId, 2),
    ]);

    const response = await inject('GET', `/communication/admin/recordings/Meeting/${meetingId}`);
    await app.close();

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toEqual({
      action: 'communication.recording_diagnosed',
      resourceType: 'Meeting',
      resourceId: meetingId,
      targetTenantId: tenantId,
      isSensitiveRead: true,
      after: { recordings: 2 },
    });
  });

  it('a diagnosis of nothing records nothing', async () => {
    const { app, inject, records } = await harness();

    const response = await inject('GET', `/communication/admin/recordings/Meeting/${u()}`);
    await app.close();

    expect(response.statusCode).toBe(404);
    expect(records).toEqual([]);
  });
});
