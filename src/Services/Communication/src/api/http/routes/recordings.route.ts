import type { FastifyInstance, FastifyReply } from 'fastify';
import { z } from 'zod';
import {
  checkPermission,
  CommunicationPermissions,
  isStaffActor,
  type CommunicationPermission,
} from '../../../domain/shared/permissions.js';
import { RecordingScope } from '../../../domain/recording/recording-session-state.js';
import { getRecordingDetails } from '../../../application/use-cases/get-recording-details.js';
import { deleteRecording } from '../../../application/use-cases/delete-recording.js';
import type { AuthenticatedPrincipal } from '../../../infrastructure/jwks/jwt-verifier.js';
import { requirePermission } from '../plugins/require-permission.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { errorBody } from '../../../domain/shared/result.js';

const IdParams = z.object({ id: z.string().uuid() });
const RecordingParams = z.object({ id: z.string().uuid(), recordingId: z.string().uuid() });

/**
 * F7 (contrato 9.6): ficha de la grabacion de una reunion o llamada. El permiso de entrada es el de
 * unirse/llamar (participantes y portal). E-14: el personal ve lo mismo que en la biblioteca; el de grabar
 * solo abre llamadas con un cliente que ve, y quien no la ve recibe 404.
 */
export async function registerRecordingRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  app.get(
    '/communication/meetings/:id/recording',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.MeetingJoin)] },
    async (request, reply) => {
      const principal = request.principal;
      if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
      return sendDetails(reply, container, principal, RecordingScope.Meeting, IdParams.parse(request.params).id, CommunicationPermissions.MeetingRecord);
    },
  );

  app.get(
    '/communication/calls/:id/recording',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.CallStart)] },
    async (request, reply) => {
      const principal = request.principal;
      if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
      return sendDetails(reply, container, principal, RecordingScope.Call, IdParams.parse(request.params).id, CommunicationPermissions.CallRecord);
    },
  );

  // CG-07 (D-14): borrar una grabación (con su transcript y sus pistas).
  for (const [segment, scope] of [
    ['meetings', RecordingScope.Meeting],
    ['calls', RecordingScope.Call],
  ] as const) {
    app.delete(`/communication/${segment}/:id/recordings/:recordingId`, { preHandler: [app.authenticate] }, async (request, reply) => {
      const principal = request.principal;
      if (!principal) return reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
      const params = RecordingParams.safeParse(request.params);
      if (!params.success) return reply.code(400).send({ code: 'Validation.Failed', message: 'Invalid recording id.' });
      if (!(await canDeleteRecordings(principal, container))) {
        return reply.code(403).send({ code: 'Recording.Forbidden', message: 'Only an office administrator can delete recordings.' });
      }
      const result = await deleteRecording(
        {
          tenantId: principal.tenantId,
          actorUserId: principal.userId,
          scope,
          scopeId: params.data.id,
          recordingId: params.data.recordingId,
          correlationId: request.id,
        },
        container,
      );
      if (result.isSuccess) return reply.code(204).send();
      const code = result.error.code;
      const status = code === 'Recording.NotFound' ? 404 : code === 'Recording.StorageUnavailable' ? 503 : 409;
      return reply.code(status).send(errorBody(result.error));
    });
  }
}

/** Administrador de la oficina, o personal con `communication.settings.manage` (la retención de grabaciones). */
async function canDeleteRecordings(principal: AuthenticatedPrincipal, container: AppContainer): Promise<boolean> {
  if (principal.actorType === 'TenantAdmin') return true;
  if (principal.actorType !== 'TenantEmployee') return false;
  return (await checkPermission(principal, CommunicationPermissions.SettingsManage, container.userPermissions)).allowed;
}

async function sendDetails(
  reply: FastifyReply,
  container: AppContainer,
  principal: AuthenticatedPrincipal,
  scope: RecordingScope,
  scopeId: string,
  recordPermission: CommunicationPermission,
): Promise<FastifyReply> {
  const holdsRecordPermission =
    isStaffActor(principal.actorType) && (await checkPermission(principal, recordPermission, container.userPermissions)).allowed;
  const result = await getRecordingDetails(
    {
      viewer: { tenantId: principal.tenantId, userId: principal.userId, actorType: principal.actorType, holdsRecordPermission },
      scope,
      scopeId,
    },
    container,
  );
  if (!result.isSuccess) {
    const status = result.error.code.endsWith('.NotFound') ? 404 : 403;
    return reply.code(status).send(errorBody(result.error));
  }
  return reply.send(result.value);
}
