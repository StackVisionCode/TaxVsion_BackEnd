import type { FastifyInstance, FastifyRequest } from 'fastify';
import { z } from 'zod';
import {
  checkPermission,
  permissionCheckHttpStatus,
  CommunicationPermissions,
  PlatformPermissions,
  isPlatformAdmin as isPlatformAdminActorType,
} from '../../../domain/shared/permissions.js';
import { openSupportTicket } from '../../../application/use-cases/open-support-ticket.js';
import {
  claimSupportTicket,
  closeSupportTicket,
  resolveSupportTicket,
  reassignSupportTicket,
  escalateSupportTicket,
  reopenSupportTicket,
} from '../../../application/use-cases/support-actions.js';
import {
  getSupportTicket,
  listSupportTicketsForAgent,
  countSupportTicketsForAgent,
  listSupportTicketsForCustomer,
} from '../../../application/use-cases/support-queries.js';
import { getSupportAgentMessages } from '../../../application/use-cases/get-support-agent-messages.js';
import {
  recordSupportRead,
  SupportReadActions,
  type SupportDeskActor,
} from '../../../application/use-cases/support-chat-access.js';
import {
  completeSupportAttachmentUpload,
  createSupportAttachmentUpload,
  getSupportAttachmentDownloadUrl,
  getSupportAttachmentMetadata,
} from '../../../application/use-cases/support-attachments.js';
import { PlatformOperatorActionOutcomes } from '../../../contracts/events/platform-operator-events.js';
import { cloudStorageUploadFailure } from '../cloudstorage-upload-failure.js';
import { CloudStorageUploadError } from '../../../infrastructure/cloudstorage/http-cloudstorage-upload-client.js';
import { attachmentHttpStatus } from './conversations.route.js';
import { searchSupportAgents } from '../../../application/use-cases/search-support-agents.js';
import {
  claimOfficeSupportTicket,
  isOfficeSupportDesk,
  listOfficeSupportTickets,
} from '../../../application/use-cases/office-support.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { resolveDisplayName } from '../../socket/handlers/resolve-display-name.js';
import { OptionalBooleanQuery } from '../schemas/strict-boolean-query.js';
import { errorBody } from '../../../domain/shared/result.js';
import { authenticatedPrincipal } from '../authenticated-principal.js';
import { operatorOf } from '../platform-operator-of.js';
import type { AuthenticatedPrincipal } from '../../../infrastructure/jwks/jwt-verifier.js';

const OpenBody = z.object({
  subject: z.string().min(1).max(200),
  category: z.enum(['Billing', 'Technical', 'Account', 'Other']).default('Other'),
  priority: z.enum(['Low', 'Normal', 'High', 'Urgent']).default('Normal'),
  initialMessage: z.string().max(4000).optional(),
  // CG-11: el cliente elige "My office" (Office, por defecto) o "Technical problem with the app" (Platform).
  route: z.enum(['Office', 'Platform']).optional(),
});

const ReassignBody = z.object({ newAgentUserId: z.string().uuid() });
const EscalateBody = z.object({ newPriority: z.enum(['Low', 'Normal', 'High', 'Urgent']) });
const ReopenBody = z.object({ reason: z.string().max(500).optional() });

const ListQuery = z.object({
  page: z.coerce.number().int().min(1).default(1),
  size: z.coerce.number().int().min(1).max(100).default(20),
  includeClosed: OptionalBooleanQuery,
  view: z.enum(['customer', 'agent', 'office']).optional(),
  mine: OptionalBooleanQuery,
  // Filtros de la bandeja del agente (consola), en el servidor.
  status: z.enum(['Open', 'Claimed', 'WaitingCustomer', 'WaitingAgent', 'Resolved', 'Closed']).optional(),
  priority: z.enum(['Low', 'Normal', 'High', 'Urgent']).optional(),
  category: z.enum(['Billing', 'Technical', 'Account', 'Other']).optional(),
  tenantId: z.string().uuid().optional(),
  assignedAgentUserId: z.string().uuid().optional(),
  q: z.string().trim().min(2).max(100).optional(),
  fromUtc: z.string().datetime({ offset: true }).optional(),
  toUtc: z.string().datetime({ offset: true }).optional(),
});

const AttachmentParams = z.object({ id: z.string().uuid(), fileId: z.string().uuid() });
const CreateUploadBody = z.object({
  originalName: z.string().min(1).max(255),
  contentType: z.string().min(1).max(255),
  sizeBytes: z.number().int().positive(),
});

const AgentSearchQuery = z.object({
  q: z.string().trim().min(1).max(100),
  limit: z.coerce.number().int().min(1).max(25).optional(),
});

const IdParams = z.object({ id: z.string().uuid() });

const MessagesQuery = z.object({
  take: z.coerce.number().int().min(1).max(100).default(50),
  before: z.string().datetime().optional(),
});

export async function registerSupportRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  // Del lado de TaxOffix: el tenant de plataforma o un operador. Sus lecturas y acciones quedan registradas.
  const isPlatformSide = (principal: AuthenticatedPrincipal): boolean =>
    principal.tenantId === container.platform.getPlatformTenantId() || isPlatformAdminActorType(principal.actorType);

  /**
   * Quién atiende: agente (`communication.support.agent`) o supervisor (`platform.support.supervise`, solo del lado
   * de TaxOffix). El tipo de actor ya no da acceso por sí solo: con el pasa todo en Legacy, PlatformAdmin lo tiene todo.
   */
  const supportActor = async (
    request: FastifyRequest,
    principal: AuthenticatedPrincipal,
    ticketId?: string,
  ): Promise<SupportDeskActor> => {
    const hasAgentPermission =
      (await checkPermission(principal, CommunicationPermissions.SupportAgent, container.userPermissions)).allowed ||
      (await atOfficeDesk(principal, ticketId));
    const platformSide = isPlatformSide(principal);
    const canSupervise =
      platformSide &&
      (await checkPermission(principal, PlatformPermissions.SupportSupervise, container.userPermissions)).allowed;
    return {
      userId: principal.userId,
      tenantId: principal.tenantId,
      hasAgentPermission,
      canSupervise,
      isPlatformSide: platformSide,
      ip: request.ip,
      correlationId: request.id,
    };
  };

  // CG-11: en un pedido a la oficina, el staff que ve al cliente atiende como agente.
  const atOfficeDesk = async (principal: AuthenticatedPrincipal, ticketId?: string): Promise<boolean> => {
    if (!ticketId) return false;
    const ticket = await container.supportTickets.findById(ticketId);
    return ticket ? isOfficeSupportDesk(ticket, principal, container) : false;
  };

  // Acción de soporte hecha desde la plataforma (no por quien abrió el ticket): sin textos libres.
  const auditSupportAction = async (
    request: FastifyRequest,
    principal: AuthenticatedPrincipal,
    ticketId: string,
    verb: 'claimed' | 'resolved' | 'reassigned' | 'escalated' | 'reopened' | 'closed',
    snapshots: { before?: object; after?: object } = {},
  ): Promise<void> => {
    if (!isPlatformSide(principal)) return;
    const ticket = await container.supportTickets.findById(ticketId);
    if (!ticket || ticket.isOpenedBy(principal.userId, principal.tenantId)) return;
    await container.operatorAudit.record(operatorOf(request, principal), {
      action: `communication.support_ticket_${verb}`,
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      ...snapshots,
    });
  };

  // POST /communication/support — el customer (o TenantEmployee) abre un ticket.
  app.post('/communication/support', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const openPermCheck = await checkPermission(
      principal,
      CommunicationPermissions.SupportOpen,
      container.userPermissions,
    );
    if (!openPermCheck.allowed) {
      return reply
        .code(permissionCheckHttpStatus(openPermCheck))
        .send(errorBody(openPermCheck));
    }
    if (principal.tenantId === container.platform.getPlatformTenantId()) {
      return reply
        .code(400)
        .send({
          code: 'Support.PlatformCannotOpen',
          message: 'Platform users open tickets from a customer tenant only.',
        });
    }
    const body = OpenBody.parse(request.body);
    const openerEmail = typeof principal.raw['email'] === 'string' ? principal.raw['email'] : undefined;
    const openerDisplayName = await resolveDisplayName(
      container.userDirectory,
      principal.userId,
      openerEmail,
    );
    const result = await openSupportTicket(
      {
        tenantId: principal.tenantId,
        correlationId: request.id,
        opener: { userId: principal.userId, displayName: openerDisplayName, actorType: principal.actorType },
        subject: body.subject,
        category: body.category,
        priority: body.priority,
        ...(body.initialMessage !== undefined ? { initialMessage: body.initialMessage } : {}),
        ...(body.route !== undefined ? { route: body.route } : {}),
      },
      container,
    );
    if (!result.isSuccess) {
      return reply.code(400).send(errorBody(result.error));
    }
    return reply.code(201).send(result.value);
  });

  // GET /communication/support — view depende de si el actor es agente o customer.
  app.get('/communication/support', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const query = ListQuery.parse(request.query);
    const isPlatformTenant = principal.tenantId === container.platform.getPlatformTenantId();
    const actor = await supportActor(request, principal);
    const view =
      query.view ?? (isPlatformTenant && (actor.hasAgentPermission || actor.canSupervise) ? 'agent' : 'customer');

    // CG-11: bandeja de soporte de la oficina (pedidos de sus clientes).
    if (view === 'office') {
      const result = await listOfficeSupportTickets(
        {
          tenantId: principal.tenantId,
          staff: principal,
          page: query.page,
          size: query.size,
          ...(query.includeClosed !== undefined ? { includeClosed: query.includeClosed } : {}),
        },
        container,
      );
      if (!result.isSuccess) return reply.code(403).send(errorBody(result.error));
      return reply.send(result.value);
    }

    if (view === 'agent') {
      if (!isPlatformTenant || (!actor.hasAgentPermission && !actor.canSupervise)) {
        return reply
          .code(403)
          .send({ code: 'Auth.Forbidden', message: 'Missing communication.support.agent.' });
      }
      const filters = {
        ...(query.status ? { status: query.status } : {}),
        ...(query.priority ? { priority: query.priority } : {}),
        ...(query.category ? { category: query.category } : {}),
        ...(query.tenantId ? { tenantId: query.tenantId } : {}),
        ...(query.assignedAgentUserId ? { assignedAgentUserId: query.assignedAgentUserId } : {}),
        ...(query.q ? { q: query.q } : {}),
        ...(query.fromUtc ? { fromUtc: new Date(query.fromUtc) } : {}),
        ...(query.toUtc ? { toUtc: new Date(query.toUtc) } : {}),
      };
      // Pedir los cerrados por estado los incluye.
      const includeClosed = query.includeClosed ?? (query.status === 'Closed' ? true : undefined);
      const result = await listSupportTicketsForAgent(
        {
          agentTenantId: container.platform.getPlatformTenantId(),
          actorUserId: principal.userId,
          // Sin supervisión: solo sus tickets y la cola sin asignar.
          isPlatformAdmin: actor.canSupervise,
          ...(query.mine === true ? { assignedAgentId: principal.userId } : {}),
          page: query.page,
          size: query.size,
          ...(includeClosed !== undefined ? { includeClosed } : {}),
          ...(Object.keys(filters).length > 0 ? { filters } : {}),
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(400).send(errorBody(result.error));
      }
      // La bandeja completa del supervisor es lectura sensible: solo cuántos, nunca el texto buscado.
      if (actor.canSupervise && query.mine !== true) {
        await container.operatorAudit.record(operatorOf(request, principal), {
          action: SupportReadActions.TicketsListed,
          resourceType: 'SupportTicket',
          resourceId: 'inbox',
          targetTenantId: query.tenantId ?? null,
          isSensitiveRead: true,
          after: { items: result.value.items.length },
        });
      }
      return reply.send(result.value);
    }

    const result = await listSupportTicketsForCustomer(
      {
        tenantId: principal.tenantId,
        openedByUserId: principal.userId,
        page: query.page,
        size: query.size,
        ...(query.includeClosed !== undefined ? { includeClosed: query.includeClosed } : {}),
      },
      container,
    );
    if (!result.isSuccess) {
      return reply.code(400).send(errorBody(result.error));
    }
    return reply.send(result.value);
  });

  // GET /communication/support/counts — conteos para el Overview de la consola (solo números).
  app.get('/communication/support/counts', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const isPlatformTenant = principal.tenantId === container.platform.getPlatformTenantId();
    const actor = await supportActor(request, principal);
    if (!isPlatformTenant || (!actor.hasAgentPermission && !actor.canSupervise)) {
      return reply
        .code(403)
        .send({ code: 'Auth.Forbidden', message: 'Missing communication.support.agent.' });
    }
    const counts = await countSupportTicketsForAgent(
      {
        agentTenantId: container.platform.getPlatformTenantId(),
        actorUserId: principal.userId,
        canSupervise: actor.canSupervise,
      },
      container,
    );
    return reply.send(counts);
  });

  // GET /communication/support/agents — lookup de agentes elegibles para reassign.
  app.get('/communication/support/agents', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const isPlatformTenant = principal.tenantId === container.platform.getPlatformTenantId();
    const actor = await supportActor(request, principal);
    if (!isPlatformTenant || (!actor.hasAgentPermission && !actor.canSupervise)) {
      return reply
        .code(403)
        .send({ code: 'Auth.Forbidden', message: 'Missing communication.support.agent.' });
    }

    const query = AgentSearchQuery.parse(request.query);
    const result = await searchSupportAgents(
      {
        agentTenantId: container.platform.getPlatformTenantId(),
        query: query.q,
        ...(query.limit !== undefined ? { limit: query.limit } : {}),
      },
      container,
    );
    return reply.send(result);
  });

  // GET /communication/support/:id — detalle del ticket para customer/agente autorizado.
  app.get('/communication/support/:id', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const params = IdParams.parse(request.params);
    const actor = await supportActor(request, principal, params.id);
    const read = (asSupervisor: boolean) =>
      getSupportTicket(
        {
          ticketId: params.id,
          actor: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            hasAgentPermission: actor.hasAgentPermission,
            isPlatformAdmin: asSupervisor,
          },
        },
        container,
      );
    let result = await read(false);
    // Solo por supervisión: la lectura queda registrada (también si se niega del lado de TaxOffix).
    if (!result.isSuccess && result.error.code === 'Auth.Forbidden' && actor.isPlatformSide) {
      if (actor.canSupervise) result = await read(true);
      const ticket = await container.supportTickets.findById(params.id);
      if (ticket) {
        await recordSupportRead(
          container,
          actor,
          ticket,
          SupportReadActions.TicketRead,
          result.isSuccess ? PlatformOperatorActionOutcomes.Succeeded : PlatformOperatorActionOutcomes.Denied,
        );
      }
    }
    if (!result.isSuccess) {
      const status =
        result.error.code === 'Support.NotFound' ? 404 : result.error.code === 'Auth.Forbidden' ? 403 : 400;
      return reply.code(status).send(errorBody(result.error));
    }
    return reply.send(result.value);
  });

  // GET /communication/support/:id/messages — historial del chat del ticket para el AGENTE
  // (la conversación vive en el tenant del cliente; se lee cross-tenant como el placeholder "Support Team").
  app.get(
    '/communication/support/:id/messages',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const query = MessagesQuery.parse(request.query);
      const actor = await supportActor(request, principal);
      const result = await getSupportAgentMessages(
        {
          ticketId: params.id,
          agent: actor,
          take: query.take,
          ...(query.before !== undefined ? { beforeUtc: query.before } : {}),
        },
        container,
      );
      if (!result.isSuccess) {
        const status =
          result.error.code === 'Support.NotFound' ? 404 : result.error.code === 'Auth.Forbidden' ? 403 : 400;
        return reply.code(status).send({
          code: result.error.code,
          message: result.error.message,
        });
      }
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/claim — agente reclama un ticket Open.
  app.post('/communication/support/:id/claim', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const params = IdParams.parse(request.params);
    const actor = await supportActor(request, principal, params.id);
    // CG-11: en un pedido a la oficina, quien lo toma entra al chat con su nombre.
    const target = await container.supportTickets.findById(params.id);
    if (target?.route === 'Office') {
      const email = typeof principal.raw['email'] === 'string' ? principal.raw['email'] : undefined;
      const office = await claimOfficeSupportTicket(
        {
          ticketId: params.id,
          correlationId: request.id,
          staff: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            actorType: principal.actorType,
            displayName: await resolveDisplayName(container.userDirectory, principal.userId, email),
          },
        },
        container,
      );
      if (!office.isSuccess) {
        return reply.code(office.error.code === 'Auth.Forbidden' ? 403 : 400).send(errorBody(office.error));
      }
      return reply.send(office.value);
    }
    const result = await claimSupportTicket(
      {
        correlationId: request.id,
        ticketId: params.id,
        agent: {
          userId: principal.userId,
          tenantId: principal.tenantId,
          hasAgentPermission: actor.hasAgentPermission,
          isPlatformAdmin: actor.canSupervise,
        },
      },
      container,
    );
    if (!result.isSuccess) {
      return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
        code: result.error.code,
        message: result.error.message,
      });
    }
    await auditSupportAction(request, principal, params.id, 'claimed', {
      after: { assignedAgentId: result.value.assignedAgentId },
    });
    return reply.send(result.value);
  });

  // POST /communication/support/:id/resolve — cualquiera de las dos partes.
  app.post(
    '/communication/support/:id/resolve',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const actor = await supportActor(request, principal, params.id);
      const result = await resolveSupportTicket(
        {
          correlationId: request.id,
          ticketId: params.id,
          actor: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            hasAgentPermission: actor.hasAgentPermission,
            isPlatformAdmin: actor.canSupervise,
          },
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
          code: result.error.code,
          message: result.error.message,
        });
      }
      await auditSupportAction(request, principal, params.id, 'resolved');
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/reassign — agente o PlatformAdmin reasigna a otro agente.
  app.post(
    '/communication/support/:id/reassign',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const body = ReassignBody.parse(request.body);
      const actor = await supportActor(request, principal);
      const hasAgentPerm = actor.hasAgentPermission;
      const isPlatformAdmin = actor.canSupervise;
      const result = await reassignSupportTicket(
        {
          correlationId: request.id,
          ticketId: params.id,
          actor: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            hasAgentPermission: hasAgentPerm,
            isPlatformAdmin,
          },
          newAgentUserId: body.newAgentUserId,
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
          code: result.error.code,
          message: result.error.message,
        });
      }
      await auditSupportAction(request, principal, params.id, 'reassigned', {
        after: { assignedAgentId: result.value.newAgentId },
      });
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/escalate — agente o PlatformAdmin cambia prioridad.
  app.post(
    '/communication/support/:id/escalate',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const body = EscalateBody.parse(request.body);
      const actor = await supportActor(request, principal);
      const hasAgentPerm = actor.hasAgentPermission;
      const isPlatformAdmin = actor.canSupervise;
      const result = await escalateSupportTicket(
        {
          correlationId: request.id,
          ticketId: params.id,
          actor: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            hasAgentPermission: hasAgentPerm,
            isPlatformAdmin,
          },
          newPriority: body.newPriority,
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
          code: result.error.code,
          message: result.error.message,
        });
      }
      await auditSupportAction(request, principal, params.id, 'escalated', {
        before: { priority: result.value.previousPriority },
        after: { priority: result.value.newPriority },
      });
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/reopen — opener, agente asignado o PlatformAdmin.
  app.post(
    '/communication/support/:id/reopen',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const body = ReopenBody.safeParse(request.body);
      const result = await reopenSupportTicket(
        {
          correlationId: request.id,
          ticketId: params.id,
          actor: {
            userId: principal.userId,
            tenantId: principal.tenantId,
            isPlatformAdmin: (await supportActor(request, principal, params.id)).canSupervise,
          },
          reason: body.success ? (body.data.reason ?? null) : null,
        },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
          code: result.error.code,
          message: result.error.message,
        });
      }
      await auditSupportAction(request, principal, params.id, 'reopened');
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/close — opener, agente asignado o PlatformAdmin.
  app.post('/communication/support/:id/close', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = authenticatedPrincipal(request);
    const params = IdParams.parse(request.params);
    const actor = await supportActor(request, principal, params.id);
    const result = await closeSupportTicket(
      {
        correlationId: request.id,
        ticketId: params.id,
        actor: {
          userId: principal.userId,
          tenantId: principal.tenantId,
          hasAgentPermission: actor.hasAgentPermission,
          isPlatformAdmin: actor.canSupervise,
        },
      },
      container,
    );
    if (!result.isSuccess) {
      return reply.code(result.error.code === 'Auth.Forbidden' ? 403 : 400).send({
        code: result.error.code,
        message: result.error.message,
      });
    }
    await auditSupportAction(request, principal, params.id, 'closed');
    return reply.send(result.value);
  });

  // Errores de los adjuntos del ticket: los del ticket primero, luego los del adjunto.
  const supportAttachmentStatus = (code: string): number =>
    code === 'Support.NotFound' ? 404 : code === 'Auth.Forbidden' ? 403 : code === 'Support.Terminal' ? 409 : attachmentHttpStatus(code);

  // GET /communication/support/:id/attachments/:fileId — metadatos del adjunto del chat del ticket.
  app.get(
    '/communication/support/:id/attachments/:fileId',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = AttachmentParams.parse(request.params);
      const result = await getSupportAttachmentMetadata(
        { ticketId: params.id, fileId: params.fileId, actor: await supportActor(request, principal) },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(supportAttachmentStatus(result.error.code)).send(errorBody(result.error));
      }
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/attachments/:fileId/download-url — URL firmada corta de CloudStorage.
  app.post(
    '/communication/support/:id/attachments/:fileId/download-url',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = AttachmentParams.parse(request.params);
      const result = await getSupportAttachmentDownloadUrl(
        { ticketId: params.id, fileId: params.fileId, actor: await supportActor(request, principal) },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(supportAttachmentStatus(result.error.code)).send(errorBody(result.error));
      }
      return reply.send(result.value);
    },
  );

  // POST /communication/support/:id/attachments/upload — el agente asignado sube como «Support Team».
  app.post(
    '/communication/support/:id/attachments/upload',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = IdParams.parse(request.params);
      const body = CreateUploadBody.parse(request.body);
      try {
        const result = await createSupportAttachmentUpload(
          { ticketId: params.id, actor: await supportActor(request, principal), ...body },
          container,
        );
        if (!result.isSuccess) {
          return reply.code(supportAttachmentStatus(result.error.code)).send(errorBody(result.error));
        }
        return reply.code(201).send(result.value);
      } catch (err) {
        // Igual que el chat: un 4xx de CloudStorage (tipo, tamaño, cuota) se refleja; el resto es 502.
        if (err instanceof CloudStorageUploadError) {
          const failure = cloudStorageUploadFailure(err, principal.actorType, 'Chat.Attachment.UploadFailed');
          return reply.code(failure.status).send(failure.body);
        }
        throw err;
      }
    },
  );

  // POST /communication/support/:id/attachments/:fileId/complete — cierra la subida y dispara el escaneo.
  app.post(
    '/communication/support/:id/attachments/:fileId/complete',
    { preHandler: [app.authenticate] },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      const params = AttachmentParams.parse(request.params);
      const result = await completeSupportAttachmentUpload(
        { ticketId: params.id, fileId: params.fileId, actor: await supportActor(request, principal) },
        container,
      );
      if (!result.isSuccess) {
        return reply.code(supportAttachmentStatus(result.error.code)).send(errorBody(result.error));
      }
      return reply.code(202).send(result.value);
    },
  );
}
