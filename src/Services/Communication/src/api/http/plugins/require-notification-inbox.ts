import type { FastifyReply, FastifyRequest } from 'fastify';
import {
  checkActiveSubject,
  checkPermission,
  CommunicationPermissions,
  isPlatformAdmin,
  permissionCheckHttpStatus,
  type PermissionCheckResult,
  type PermissionSubject,
} from '../../../domain/shared/permissions.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { errorBody } from '../../../domain/shared/result.js';

/**
 * Bandeja de notificaciones propia. La oficina exige `communication.notification.read`; el operador de la oficina de
 * plataforma (token de la consola) no puede recibir ese permiso, y su bandeja es solo suya (avisos al agente): le basta
 * seguir activo y con el token vigente.
 */
export async function checkNotificationInbox(
  subject: PermissionSubject,
  container: Pick<AppContainer, 'userPermissions' | 'platform'>,
): Promise<PermissionCheckResult> {
  const result = await checkPermission(subject, CommunicationPermissions.NotificationRead, container.userPermissions);
  if (result.allowed || result.code !== 'Auth.Forbidden') return result;
  const platformOperator =
    isPlatformAdmin(subject.actorType) && subject.tenantId === container.platform.getPlatformTenantId();
  return platformOperator ? checkActiveSubject(subject, container.userPermissions) : result;
}

/** `preHandler` de las rutas de la bandeja; va después de `app.authenticate`. */
export function requireNotificationInbox(container: Pick<AppContainer, 'userPermissions' | 'platform'>) {
  return async function requireNotificationInboxPreHandler(request: FastifyRequest, reply: FastifyReply): Promise<void> {
    const principal = request.principal;
    if (!principal) {
      await reply.code(401).send({ code: 'Auth.Unauthenticated', message: 'Authentication required.' });
      return;
    }
    const result = await checkNotificationInbox(principal, container);
    if (!result.allowed) {
      await reply.code(permissionCheckHttpStatus(result)).send(errorBody(result));
    }
  };
}
