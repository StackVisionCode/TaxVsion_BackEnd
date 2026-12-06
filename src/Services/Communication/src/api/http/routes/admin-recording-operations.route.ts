import type { FastifyInstance, FastifyReply, FastifyRequest } from 'fastify';
import { z } from 'zod';
import { PlatformPermissions } from '../../../domain/shared/permissions.js';
import {
  listFailedRecordings,
  listFailedTranscripts,
  listRecordingBytesByTenant,
  listStuckRecordings,
  listUnpurgedTracks,
  OPERATIONS_DEFAULT_TAKE,
  OPERATIONS_MAX_TAKE,
  STUCK_COMPOSING_DEFAULT_MINUTES,
  transcriptQueueStatus,
} from '../../../application/use-cases/recording-operations-queries.js';
import type { OperationsPageRequest } from '../../../application/ports/recording-operations-reader.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { requirePlatformPermission, type PlatformDenial } from '../require-platform-permission.js';
import { operatorOf } from '../platform-operator-of.js';

const PageQuery = z.object({
  skip: z.coerce.number().int().min(0).default(0),
  // Tope 100: lo que se pida de más se recorta.
  take: z.coerce
    .number()
    .int()
    .min(1)
    .default(OPERATIONS_DEFAULT_TAKE)
    .transform((take) => Math.min(take, OPERATIONS_MAX_TAKE)),
  tenantId: z.string().uuid().optional(),
});

const StuckQuery = PageQuery.extend({
  minutes: z.coerce.number().int().min(1).max(43_200).default(STUCK_COMPOSING_DEFAULT_MINUTES),
});

function pageOf(query: z.infer<typeof PageQuery>): OperationsPageRequest {
  return { skip: query.skip, take: query.take, ...(query.tenantId ? { tenantId: query.tenantId } : {}) };
}

/**
 * V2-F8-L04: grabaciones y transcripts atascados o fallidos de todas las oficinas, para la consola de
 * plataforma. Solo metadatos (ids, oficina, estado, fechas, duración, bytes); las reparaciones siguen
 * por id en `admin/recordings/:scope/:id` (diagnóstico y recompose).
 */
export async function registerAdminRecordingOperationsRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  // Autenticado, PlatformAdmin y con el permiso; null = sigue la ruta.
  const deny = async (request: FastifyRequest): Promise<PlatformDenial | null> => {
    const principal = request.principal;
    if (!principal) return { status: 401, body: { code: 'Auth.Unauthenticated', message: 'Authentication required.' } };
    return requirePlatformPermission(principal, PlatformPermissions.ContentMetadataRead, container);
  };

  // Lectura sensible del operador (metadatos de varias oficinas): el filtro de oficina y cuántas filas, nada más.
  const recordRead = (request: FastifyRequest, path: string, action: string, tenantId: string | null, total?: number) =>
    request.principal
      ? container.operatorAudit.record(operatorOf(request, request.principal), {
          action: `communication.operations_${action}`,
          resourceType: 'CommunicationOperations',
          resourceId: path,
          targetTenantId: tenantId,
          isSensitiveRead: true,
          ...(total !== undefined ? { after: { total } } : {}),
        })
      : Promise.resolve();

  const invalid = (reply: FastifyReply, error: z.ZodError) =>
    reply.code(400).send({ code: 'Validation.Failed', message: error.issues[0]?.message ?? 'Invalid query.' });

  app.get('/communication/admin/operations/recordings/stuck', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = StuckQuery.safeParse(request.query);
    if (!query.success) return invalid(reply, query.error);
    const view = await listStuckRecordings(
      { olderThanMinutes: query.data.minutes, page: pageOf(query.data) },
      { recordingOperations: container.recordingOperations },
    );
    await recordRead(request, 'recordings/stuck', 'stuck_recordings_listed', query.data.tenantId ?? null, view.total);
    return reply.send(view);
  });

  app.get('/communication/admin/operations/recordings/failed', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = PageQuery.safeParse(request.query);
    if (!query.success) return invalid(reply, query.error);
    const view = await listFailedRecordings({ page: pageOf(query.data) }, { recordingOperations: container.recordingOperations });
    await recordRead(request, 'recordings/failed', 'failed_recordings_listed', query.data.tenantId ?? null, view.total);
    return reply.send(view);
  });

  app.get('/communication/admin/operations/recordings/unpurged-tracks', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = PageQuery.safeParse(request.query);
    if (!query.success) return invalid(reply, query.error);
    const view = await listUnpurgedTracks(
      { page: pageOf(query.data) },
      { recordingOperations: container.recordingOperations, effectiveSettings: container.effectiveSettings },
    );
    await recordRead(request, 'recordings/unpurged-tracks', 'unpurged_tracks_listed', query.data.tenantId ?? null, view.total);
    return reply.send(view);
  });

  app.get('/communication/admin/operations/recordings/bytes-by-tenant', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = PageQuery.safeParse(request.query);
    if (!query.success) return invalid(reply, query.error);
    const view = await listRecordingBytesByTenant({ page: pageOf(query.data) }, { recordingOperations: container.recordingOperations });
    await recordRead(request, 'recordings/bytes-by-tenant', 'recording_bytes_listed', query.data.tenantId ?? null, view.total);
    return reply.send(view);
  });

  app.get('/communication/admin/operations/transcripts/failed', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = PageQuery.safeParse(request.query);
    if (!query.success) return invalid(reply, query.error);
    const view = await listFailedTranscripts({ page: pageOf(query.data) }, { recordingOperations: container.recordingOperations });
    await recordRead(request, 'transcripts/failed', 'failed_transcripts_listed', query.data.tenantId ?? null, view.total);
    return reply.send(view);
  });

  app.get('/communication/admin/operations/transcripts/queue', { preHandler: [app.authenticate] }, async (request, reply) => {
    const denied = await deny(request);
    if (denied) return reply.code(denied.status).send(denied.body);
    const view = await transcriptQueueStatus({
      recordingOperations: container.recordingOperations,
      transcriptQueue: container.transcriptQueue,
    });
    await recordRead(request, 'transcripts/queue', 'transcript_queue_read', null);
    return reply.send(view);
  });
}
