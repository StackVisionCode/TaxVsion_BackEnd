import { getMyOfficeContact } from '../../../application/use-cases/get-my-office-contact.js';
import type { FastifyInstance, FastifyReply, FastifyRequest } from 'fastify';
import { z } from 'zod';
import { CommunicationPermissions } from '../../../domain/shared/permissions.js';
import { requirePermission } from '../plugins/require-permission.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { searchEmployeeDirectory } from '../../../application/use-cases/search-employee-directory.js';
import { searchCustomerDirectory } from '../../../application/use-cases/search-customer-directory.js';
import { isStaffActor } from '../../../domain/shared/permissions.js';
import { DIRECTORY_PAGE_MAX, pageCustomerDirectory, pageStaffDirectory } from '../../../application/use-cases/page-chat-directory.js';
import { errorBody } from '../../../domain/shared/result.js';
import { authenticatedPrincipal } from '../authenticated-principal.js';

// F8c (T-14): rail del chat; `q` opcional, cursor opaco y página de hasta 50.
const PageQuery = z.object({
  q: z.string().max(100).optional(),
  cursor: z.string().max(512).optional(),
  limit: z.coerce.number().int().min(1).max(DIRECTORY_PAGE_MAX).optional(),
});
const INVALID_PAGE = { code: 'Directory.InvalidSearch', message: 'q max 100 characters; limit must be 1-50.' } as const;

const SearchQuery = z.object({
  q: z.string().min(1).max(100),
  limit: z.coerce.number().int().min(1).max(25).optional(),
});

const STAFF_ONLY = { code: 'Auth.Forbidden', message: 'Directory search is staff-only.' } as const;
// my-office es del cliente del portal: lista a su propio equipo, no a la plantilla.
const PORTAL_ONLY = { code: 'Auth.Forbidden', message: 'Only client portal accounts can list their office contacts.' } as const;
// Sin eco del valor recibido: el término no debe volver en errores ni en logs.
const INVALID_SEARCH = {
  code: 'Directory.InvalidSearch',
  message: 'q is required (1-100 characters); limit must be 1-25.',
} as const;

/**
 * Fase Frontend 5 — autocomplete de employees/customers al armar invitaciones
 * de meeting (InviteToMeetingPanel). Tenant-scoped via `request.principal`.
 *
 * Solo staff: `CustomerPortal`/`Guest` quedan fuera con 403. Antes estaba solo
 * `authenticate`, asi que un cliente podia enumerar la plantilla y la cartera de
 * clientes del tenant. El cliente resuelve a su preparador por otra via (la
 * conversacion ya sembrada), no por este autocomplete abierto.
 */
export async function registerDirectoryRoutes(app: FastifyInstance, container: AppContainer): Promise<void> {
  // Portal: staff asignado + admins de su oficina con quienes puede abrir chat.
  app.get(
    '/communication/directory/my-office',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatStart)] },
    async (request, reply) => {
      const principal = request.principal;
      if (!principal || principal.actorType !== 'CustomerPortal') return reply.code(403).send(PORTAL_ONLY);
      return reply.send(await getMyOfficeContact(principal, container));
    },
  );
  app.get(
    '/communication/directory/employees',
    {
      preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatStart)],
    },
    async (request, reply) => {
      const principal = authenticatedPrincipal(request);
      if (!isStaffActor(principal.actorType)) return reply.code(403).send(STAFF_ONLY);
      const query = SearchQuery.parse(request.query);
      const results = await searchEmployeeDirectory(
        {
          tenantId: principal.tenantId,
          query: query.q,
          ...(query.limit !== undefined ? { limit: query.limit } : {}),
        },
        container,
      );
      return reply.send(results);
    },
  );

  // F8c: página del rail Team (con el bloqueo empleado↔empleado calculado por fila).
  app.get(
    '/communication/directory/employees/page',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatStart)] },
    async (request, reply) => {
      const principal = request.principal;
      if (!principal || !isStaffActor(principal.actorType)) return reply.code(403).send(STAFF_ONLY);
      const parsed = PageQuery.safeParse(request.query ?? {});
      if (!parsed.success) return reply.code(400).send(INVALID_PAGE);
      const result = await pageStaffDirectory(
        {
          tenantId: principal.tenantId,
          actor: { userId: principal.userId, actorType: principal.actorType },
          query: parsed.data.q ?? null,
          cursor: parsed.data.cursor ?? null,
          ...(parsed.data.limit !== undefined ? { limit: parsed.data.limit } : {}),
        },
        container,
      );
      if (!result.isSuccess) return reply.code(400).send(errorBody(result.error));
      return reply.send(result.value);
    },
  );

  // F8c: página del rail Clients (ABAC en la consulta, `portalUserId` y bloqueo por fila). Término en el cuerpo.
  app.post(
    '/communication/directory/customers/page',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatStart)] },
    async (request, reply) => {
      const principal = request.principal;
      if (!principal || !isStaffActor(principal.actorType)) return reply.code(403).send(STAFF_ONLY);
      const parsed = PageQuery.safeParse(request.body ?? {});
      if (!parsed.success) return reply.code(400).send(INVALID_PAGE);
      const result = await pageCustomerDirectory(
        {
          tenantId: principal.tenantId,
          actor: { userId: principal.userId, actorType: principal.actorType },
          query: parsed.data.q ?? null,
          cursor: parsed.data.cursor ?? null,
          ...(parsed.data.limit !== undefined ? { limit: parsed.data.limit } : {}),
        },
        container,
      );
      if (!result.isSuccess) return reply.code(400).send(errorBody(result.error));
      return reply.send(result.value);
    },
  );

  // Misma puerta y misma lógica para las dos variantes; solo cambia de dónde sale el término.
  const customerSearchOptions = {
    preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatStart)],
  };
  const searchCustomers = async (input: unknown, request: FastifyRequest, reply: FastifyReply) => {
    const principal = authenticatedPrincipal(request);
    if (!isStaffActor(principal.actorType)) return reply.code(403).send(STAFF_ONLY);
    const parsed = SearchQuery.safeParse(input ?? {});
    if (!parsed.success) return reply.code(400).send(INVALID_SEARCH);
    const results = await searchCustomerDirectory(
      {
        tenantId: principal.tenantId,
        query: parsed.data.q,
        actorUserId: principal.userId,
        actorType: principal.actorType,
        ...(parsed.data.limit !== undefined ? { limit: parsed.data.limit } : {}),
      },
      container,
    );
    return reply.send(results);
  };

  // Solo compatibilidad durante el despliegue: el término viaja en la URL y acaba en los logs.
  app.get('/communication/directory/customers', customerSearchOptions, (request, reply) =>
    searchCustomers(request.query, request, reply),
  );

  // Variante que usan los clientes propios: el término (a menudo un email) va en el cuerpo.
  app.post('/communication/directory/customers/search', customerSearchOptions, (request, reply) =>
    searchCustomers(request.body, request, reply),
  );
}
