import type { FastifyInstance } from 'fastify';
import { z } from 'zod';
import { issueIceCredentials } from '../../../application/use-cases/issue-ice-credentials.js';
import { seesAllCustomers } from '../../../application/use-cases/customer-visibility.js';
import { getCallHistoryItem, listCallHistory } from '../../../application/use-cases/list-call-history.js';
import { isStaffActor } from '../../../domain/shared/permissions.js';
import { CommunicationPermissions } from '../../../domain/shared/permissions.js';
import { requirePermission } from '../plugins/require-permission.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { errorBody } from '../../../domain/shared/result.js';
import { authenticatedPrincipal } from '../authenticated-principal.js';

const IceQuerySchema = z.object({
  ttl: z.coerce.number().int().min(60).max(3600).optional(),
});

const HistoryQuerySchema = z.object({
  page: z.coerce.number().int().min(1).default(1),
  size: z.coerce.number().int().min(1).max(100).default(20),
  audience: z.enum(['client', 'team']).optional(),
  recorded: z.enum(['true', 'false']).optional(),
  q: z.string().trim().max(100).optional(),
});

const CallIdParamsSchema = z.object({ id: z.string().uuid() });

const CustomerCallsParamsSchema = z.object({
  customerId: z.string().uuid(),
});

const STAFF_ONLY = {
  code: 'Auth.Forbidden',
  message: 'Client call history is staff-only.',
} as const;

const CustomerCallsQuerySchema = z.object({
  // Historial por cliente: por defecto traemos hasta 100 (los volúmenes por cliente son bajos) para
  // poder calcular stats exactas (total/completed/missed/avg) sobre el conjunto devuelto.
  size: z.coerce.number().int().min(1).max(200).default(100),
});

export async function registerCallRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  // GET /communication/webrtc/ice
  app.get(
    '/communication/webrtc/ice',
    {
      preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.CallStart)],
    },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const query = IceQuerySchema.parse(request.query);
      const result = issueIceCredentials(
        {
          tenantId: principal.tenantId,
          userId: principal.userId,
          ...(query.ttl !== undefined ? { ttlSeconds: query.ttl } : {}),
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(400).send(errorBody(result.error));
      }
      return reply.send(result.value);
    },
  );

  // GET /communication/calls
  app.get(
    '/communication/calls',
    {
      preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.CallStart)],
    },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const parsed = HistoryQuerySchema.safeParse(request.query);
      if (!parsed.success) {
        return reply.code(400).send({ code: 'Call.BadQuery', message: parsed.error.message });
      }
      const query = parsed.data;
      const page = await listCallHistory(
        {
          viewer: { tenantId: principal.tenantId, userId: principal.userId, actorType: principal.actorType },
          page: query.page,
          size: query.size,
          filter: {
            ...(query.audience ? { audience: query.audience } : {}),
            ...(query.recorded === 'true' ? { recordedOnly: true } : {}),
            ...(query.q ? { search: query.q } : {}),
          },
        },
        container,
      );
      return reply.send(page);
    },
  );

  // GET /communication/calls/:id — una llamada del historial propio (deep link de la pagina Calls).
  app.get(
    '/communication/calls/:id',
    {
      preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.CallStart)],
    },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = CallIdParamsSchema.safeParse(request.params);
      if (!params.success) return reply.code(404).send({ code: 'Call.NotFound', message: 'Call not found.' });
      const result = await getCallHistoryItem(
        {
          viewer: { tenantId: principal.tenantId, userId: principal.userId, actorType: principal.actorType },
          callId: params.data.id,
        },
        container,
      );
      if (!result.isSuccess) return reply.code(404).send(errorBody(result.error));
      return reply.send(result.value);
    },
  );

  // GET /communication/customers/:customerId/calls
  // Historial de llamadas IN-APP de un cliente concreto (perfil de cliente → Activity → Call history).
  // Puente: la Call no tiene CustomerId; sus participantes son UserIds de Auth. Resolvemos el UserId del
  // PORTAL del cliente (proyección CustomerPortalAccount) y listamos las llamadas donde ese usuario
  // participó = las llamadas del cliente con la oficina. Tenant-scoped por el principal.
  //
  // Solo staff: antes estaba solo `authenticate`, así que un cliente del portal podía pedir el
  // customerId de OTRO cliente y leerle el historial completo de llamadas. Además, cuando la
  // visibilidad por asignación está activa, un empleado que no ve a todos los clientes solo ve el
  // historial de los que tiene asignados — mismo criterio que el picker de clientes.
  app.get(
    '/communication/customers/:customerId/calls',
    {
      preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.CallStart)],
    },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      if (!isStaffActor(principal.actorType)) return reply.code(403).send(STAFF_ONLY);
      const params = CustomerCallsParamsSchema.parse(request.params);
      const query = CustomerCallsQuerySchema.parse(request.query);

      const settings = await container.settings.get(principal.tenantId);
      const restrictToAssigned =
        container.assignmentVisibilityEnabled || settings.restrictCustomerChatToAssignedPreparer;
      if (restrictToAssigned && !(await seesAllCustomers(principal, container.userPermissions))) {
        const isAssigned = await container.customerAssignments.isAssigned(
          principal.tenantId,
          params.customerId,
          principal.userId,
        );
        if (!isAssigned) return reply.code(403).send(STAFF_ONLY);
      }

      // D-58 (F4): el historial sale de la columna CallParticipant.CustomerId; la cuenta de portal solo
      // informa `hasPortalAccount` (si se desactiva, las llamadas pasadas siguen en la ficha).
      const portalAccount = await container.customerPortalAccounts.findActiveByCustomerId(params.customerId);
      const hasPortalAccount = !!portalAccount && portalAccount.tenantId === principal.tenantId;
      const snapshots = await container.calls.listRecentForCustomer({
        tenantId: principal.tenantId,
        customerId: params.customerId,
        take: query.size,
        skip: 0,
      });

      const items = snapshots.map((s) => ({
        id: s.id,
        kind: s.kind,
        status: s.status,
        // Dirección relativa a la OFICINA: si el cliente inició, es entrante; si no, saliente.
        direction: s.participants.some((p) => p.customerId === params.customerId && p.role === 'Caller') ? 'incoming' : 'outgoing',
        conversationId: s.conversationId,
        ringingAtUtc: s.ringingAtUtc.toISOString(),
        endedAtUtc: s.endedAtUtc ? s.endedAtUtc.toISOString() : null,
        durationSeconds: s.durationSeconds,
        recordingFileId: s.recordingFileId,
        endReason: s.endReason,
      }));

      const completedCalls = snapshots.filter((s) => s.status === 'Ended');
      const completedWithDuration = completedCalls.filter((s) => (s.durationSeconds ?? 0) > 0);
      const avgDurationSeconds =
        completedWithDuration.length > 0
          ? Math.round(
              completedWithDuration.reduce((sum, s) => sum + (s.durationSeconds ?? 0), 0) /
                completedWithDuration.length,
            )
          : null;

      return reply.send({
        items,
        stats: {
          total: snapshots.length,
          completed: completedCalls.length,
          missed: snapshots.filter((s) => s.status === 'MissedCall').length,
          avgDurationSeconds,
        },
        hasPortalAccount,
        // UserId del portal del cliente — permite iniciar una llamada (audio/video) al cliente desde su perfil.
        clientUserId: hasPortalAccount && portalAccount ? portalAccount.userId : null,
      });
    },
  );
}
