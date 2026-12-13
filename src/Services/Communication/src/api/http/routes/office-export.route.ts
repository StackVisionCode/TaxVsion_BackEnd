import type { FastifyInstance } from 'fastify';
import { exportOfficeConversations } from '../../../application/use-cases/export-office-conversations.js';
import { CommunicationPermissions } from '../../../domain/shared/permissions.js';
import { errorBody } from '../../../domain/shared/result.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { logger } from '../../../infrastructure/logger/logger.js';
import { authenticatedPrincipal } from '../authenticated-principal.js';
import { requirePermission } from '../plugins/require-permission.js';

/**
 * CP-08 (D-45): exportación de solo lectura del chat de la oficina. Solo el TenantAdmin; sirve con la oficina
 * activa, bloqueada o cerrada (ruta del inventario de exportación). El operador de plataforma no exporta.
 */
export async function registerOfficeExportRoutes(
  app: FastifyInstance,
  container: AppContainer,
): Promise<void> {
  // POST /communication/exports/conversations — CSV con todos los mensajes de la oficina.
  app.post(
    '/communication/exports/conversations',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatReply)] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      if (principal.actorType !== 'TenantAdmin') {
        return reply
          .code(403)
          .send({
            code: 'Authz.ActorTypeNotAllowed',
            message: 'Only an office administrator can export the chat.',
          });
      }

      const result = await exportOfficeConversations(
        { tenantId: principal.tenantId, userId: principal.userId, correlationId: String(request.id) },
        {
          officeChatExport: container.officeChatExport,
          // Auditoría de la descarga: quién, de qué oficina, resultado y cuántas filas; nunca el contenido.
          audit: (entry) => logger.info(entry, 'office export'),
        },
      );
      if (!result.isSuccess) return reply.code(400).send(errorBody(result.error));

      return reply
        .header('Content-Type', 'text/csv; charset=utf-8')
        .header('Content-Disposition', `attachment; filename="${result.value.fileName}"`)
        .header('Cache-Control', 'no-store')
        .send(result.value.content);
    },
  );
}
