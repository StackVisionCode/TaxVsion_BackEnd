import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { registerAdminRecordingOperationsRoutes } from '../../src/api/http/routes/admin-recording-operations.route.js';
import type {
  OperationsPage,
  OperationsPageRequest,
  RecordingOperationRow,
  RecordingOperationsReader,
  TenantRecordingBytesRow,
  TranscriptOperationRow,
  TranscriptQueueProbe,
} from '../../src/application/ports/recording-operations-reader.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import { createFakeProjectionRepository, fakeSnapshot } from '../helpers/fake-user-permissions-projection-repository.js';

const u = () => randomUUID();
const MINUTE_MS = 60_000;

// Valores que nunca deben salir en una respuesta de operación.
const LEAK = {
  title: 'Quarterly review with Jane Doe',
  participants: [{ userId: 'leak-user', displayName: 'Jane Doe' }],
  requestedByUserId: 'leak-requester',
  tracksManifestJson: '{"tracks":[{"displayName":"Jane Doe"}]}',
  recordingFileId: 'leak-file',
  composedFileId: 'leak-composed-file',
  txtFileId: 'leak-txt',
};

const RECORDING_KEYS = [
  'sessionId',
  'tenantId',
  'scope',
  'scopeId',
  'sequence',
  'state',
  'captureMode',
  'failureReason',
  'requestedAtUtc',
  'startedAtUtc',
  'stoppedAtUtc',
  'composingSinceUtc',
  'composedAtUtc',
  'readyAtUtc',
  'tracksPurgedAtUtc',
  'durationSeconds',
  'composedSizeBytes',
];

const TRANSCRIPT_KEYS = [
  'transcriptId',
  'tenantId',
  'scope',
  'scopeId',
  'recordingSessionId',
  'state',
  'failureReason',
  'createdAtUtc',
  'completedAtUtc',
  'durationSeconds',
];

function recordingRow(overrides: Partial<RecordingOperationRow> = {}): RecordingOperationRow {
  const now = Date.now();
  // Se cuelan campos de más a propósito: la respuesta solo puede llevar los de la lista.
  return {
    ...LEAK,
    id: u(),
    tenantId: u(),
    scope: 'Meeting',
    scopeId: u(),
    sequence: 1,
    state: 'Composing',
    captureMode: 'Server',
    failureReason: null,
    requestedAtUtc: new Date(now - 4 * 60 * MINUTE_MS),
    startedAtUtc: new Date(now - 4 * 60 * MINUTE_MS),
    stoppedAtUtc: new Date(now - 3 * 60 * MINUTE_MS),
    composingSinceUtc: new Date(now - 2 * 60 * MINUTE_MS),
    composedAtUtc: null,
    readyAtUtc: null,
    tracksPurgedAtUtc: null,
    durationSeconds: 3600,
    composedSizeBytes: null,
    ...overrides,
  } as RecordingOperationRow;
}

function transcriptRow(overrides: Partial<TranscriptOperationRow> = {}): TranscriptOperationRow {
  return {
    ...LEAK,
    id: u(),
    tenantId: u(),
    scope: 'Meeting',
    scopeId: u(),
    recordingSessionId: u(),
    state: 'Failed',
    failureReason: 'WhisperTimeout',
    createdAtUtc: new Date(Date.now() - 30 * MINUTE_MS),
    completedAtUtc: new Date(),
    durationSeconds: 1200,
    ...overrides,
  } as TranscriptOperationRow;
}

interface Calls {
  composingCutoff?: Date;
  tracksCutoff?: Date;
  page?: OperationsPageRequest;
}

function page<T>(items: T[], total = items.length): OperationsPage<T> {
  return { total, items };
}

function fakeReader(
  calls: Calls,
  data: {
    stuck?: RecordingOperationRow[];
    failed?: RecordingOperationRow[];
    tracks?: RecordingOperationRow[];
    bytes?: TenantRecordingBytesRow[];
    transcripts?: TranscriptOperationRow[];
    total?: number;
  } = {},
): RecordingOperationsReader {
  return {
    async listComposingBefore(cutoff, request) {
      calls.composingCutoff = cutoff;
      calls.page = request;
      return page(data.stuck ?? [], data.total);
    },
    async listFailedRecordings(request) {
      calls.page = request;
      return page(data.failed ?? [], data.total);
    },
    async listTracksUnpurgedBefore(cutoff, request) {
      calls.tracksCutoff = cutoff;
      calls.page = request;
      return page(data.tracks ?? [], data.total);
    },
    async recordingBytesByTenant(request) {
      calls.page = request;
      return page(data.bytes ?? [], data.total);
    },
    async listFailedTranscripts(request) {
      calls.page = request;
      return page(data.transcripts ?? [], data.total);
    },
    async transcriptBacklog() {
      return { processing: 3, oldestProcessingSinceUtc: new Date('2026-12-04T10:00:00.000Z') };
    },
  };
}

async function get(
  url: string,
  reader: RecordingOperationsReader,
  probe: TranscriptQueueProbe = { inspect: async () => null },
) {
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
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({ userId: principal.userId, permissions: ['platform.content.metadata.read'], actorType: 'PlatformAdmin' }),
    ]),
    recordingOperations: reader,
    transcriptQueue: probe,
    effectiveSettings: { platform: async () => ({ recordingTracksRetentionDays: 7 }) },
    operatorAudit: { record: async () => undefined },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  await registerAdminRecordingOperationsRoutes(app, container);
  await app.ready();
  const response = await app.inject({ method: 'GET', url });
  await app.close();
  return response;
}

function expectNoLeak(raw: string): void {
  for (const value of ['Jane Doe', 'Quarterly review', 'leak-user', 'leak-requester', 'leak-file', 'leak-composed-file', 'leak-txt']) {
    expect(raw).not.toContain(value);
  }
}

const BASE = '/communication/admin/operations';

describe('GET /communication/admin/operations (recordings and transcripts)', () => {
  it('stuck recordings list has no titles or participants', async () => {
    const calls: Calls = {};
    const row = recordingRow();
    const response = await get(`${BASE}/recordings/stuck`, fakeReader(calls, { stuck: [row] }));

    expect(response.statusCode).toBe(200);
    expectNoLeak(response.body);
    const body = response.json();
    expect(body).toMatchObject({ total: 1, skip: 0, take: 50, olderThanMinutes: 60 });
    expect(Object.keys(body.items[0]).sort()).toEqual([...RECORDING_KEYS, 'composingMinutes'].sort());
    expect(body.items[0]).toMatchObject({ sessionId: row.id, state: 'Composing', composingMinutes: 120 });
    // N por defecto: 60 minutos.
    expect(Date.now() - (calls.composingCutoff?.getTime() ?? 0)).toBeGreaterThanOrEqual(60 * MINUTE_MS - 1000);
    expect(Date.now() - (calls.composingCutoff?.getTime() ?? 0)).toBeLessThan(61 * MINUTE_MS);
  });

  it('stuck recordings honor minutes, tenant filter and cap take at 100', async () => {
    const calls: Calls = {};
    const tenantId = u();
    const response = await get(`${BASE}/recordings/stuck?minutes=15&take=500&skip=10&tenantId=${tenantId}`, fakeReader(calls, { total: 7 }));

    expect(response.statusCode).toBe(200);
    expect(response.json()).toMatchObject({ total: 7, skip: 10, take: 100, olderThanMinutes: 15, items: [] });
    expect(calls.page).toEqual({ skip: 10, take: 100, tenantId });
    expect(Date.now() - (calls.composingCutoff?.getTime() ?? 0)).toBeLessThan(16 * MINUTE_MS);
  });

  it('invalid paging is rejected', async () => {
    const response = await get(`${BASE}/recordings/stuck?minutes=0`, fakeReader({}));
    expect(response.statusCode).toBe(400);
    expect(response.json().code).toBe('Validation.Failed');
  });

  it('failed recordings list carries only metadata and a failure code', async () => {
    const free = recordingRow({ state: 'Failed', failureReason: 'ffmpeg: cannot open /spool/Jane Doe.webm' });
    const coded = recordingRow({ state: 'Failed', failureReason: 'CompositionTimeout' });
    const response = await get(`${BASE}/recordings/failed`, fakeReader({}, { failed: [free, coded] }));

    expect(response.statusCode).toBe(200);
    expectNoLeak(response.body);
    const body = response.json();
    expect(body.total).toBe(2);
    expect(Object.keys(body.items[0]).sort()).toEqual([...RECORDING_KEYS].sort());
    // Un motivo que no es código no sale tal cual.
    expect(body.items.map((i: { failureReason: string }) => i.failureReason)).toEqual(['Other', 'CompositionTimeout']);
  });

  it('unpurged tracks list uses the platform tracks retention and has no manifest', async () => {
    const calls: Calls = {};
    const row = recordingRow({ state: 'Ready', composedAtUtc: new Date(Date.now() - 10 * 86_400_000), composedSizeBytes: 1_048_576 });
    const response = await get(`${BASE}/recordings/unpurged-tracks`, fakeReader(calls, { tracks: [row] }));

    expect(response.statusCode).toBe(200);
    expectNoLeak(response.body);
    const body = response.json();
    expect(body).toMatchObject({ total: 1, retentionDays: 7 });
    expect(Object.keys(body.items[0]).sort()).toEqual([...RECORDING_KEYS].sort());
    expect(body.items[0].composedSizeBytes).toBe(1_048_576);
    const ageDays = (Date.now() - (calls.tracksCutoff?.getTime() ?? 0)) / 86_400_000;
    expect(ageDays).toBeGreaterThan(6.99);
    expect(ageDays).toBeLessThan(7.01);
  });

  it('recording bytes by tenant list only counts and bytes per office', async () => {
    const tenantId = u();
    const bytes = [{ tenantId, recordings: 4, composedBytes: 5_000_000, recordingsWithoutSize: 1, ...LEAK } as TenantRecordingBytesRow];
    const response = await get(`${BASE}/recordings/bytes-by-tenant`, fakeReader({}, { bytes, total: 12 }));

    expect(response.statusCode).toBe(200);
    expectNoLeak(response.body);
    const body = response.json();
    expect(body).toMatchObject({ total: 12, skip: 0, take: 50 });
    expect(body.items).toEqual([{ tenantId, recordings: 4, composedBytes: 5_000_000, recordingsWithoutSize: 1 }]);
  });

  it('failed transcripts list has no file ids or text', async () => {
    const row = transcriptRow();
    const response = await get(`${BASE}/transcripts/failed`, fakeReader({}, { transcripts: [row] }));

    expect(response.statusCode).toBe(200);
    expectNoLeak(response.body);
    const body = response.json();
    expect(Object.keys(body.items[0]).sort()).toEqual([...TRANSCRIPT_KEYS].sort());
    expect(body.items[0]).toMatchObject({ transcriptId: row.id, failureReason: 'WhisperTimeout' });
  });

  it('transcript queue depth reads the worker queue and the pending transcripts', async () => {
    const probe: TranscriptQueueProbe = {
      inspect: async () => ({ queue: 'communication-transcript-worker', ready: 5, consumers: 1, deadLetterReady: 2 }),
    };
    const response = await get(`${BASE}/transcripts/queue`, fakeReader({}), probe);

    expect(response.statusCode).toBe(200);
    expect(response.json()).toEqual({
      queue: { name: 'communication-transcript-worker', status: 'ok', ready: 5, consumers: 1, deadLetterReady: 2 },
      transcripts: { processing: 3, oldestProcessingSinceUtc: '2026-12-04T10:00:00.000Z' },
    });
  });

  it('transcript queue depth reports unavailable when the broker cannot answer', async () => {
    const response = await get(`${BASE}/transcripts/queue`, fakeReader({}));

    expect(response.statusCode).toBe(200);
    expect(response.json().queue).toEqual({ name: null, status: 'unavailable', ready: null, consumers: null, deadLetterReady: null });
    expect(response.json().transcripts.processing).toBe(3);
  });

  it('an office cannot read the operations lists', async () => {
    const principal: AuthenticatedPrincipal = {
      userId: u(),
      tenantId: u(),
      actorType: 'TenantAdmin',
      permissions: [],
      permissionVersion: 1,
      sessionId: undefined,
      jti: undefined,
      raw: {},
    };
    const container = {
      userPermissions: createFakeProjectionRepository([fakeSnapshot({ userId: principal.userId, actorType: 'TenantAdmin' })]),
      recordingOperations: fakeReader({}),
    } as unknown as AppContainer;
    const app = Fastify();
    app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
      request.principal = principal;
    });
    await registerAdminRecordingOperationsRoutes(app, container);
    const response = await app.inject({ method: 'GET', url: `${BASE}/recordings/stuck` });
    await app.close();
    expect(response.statusCode).toBe(403);
  });
});
