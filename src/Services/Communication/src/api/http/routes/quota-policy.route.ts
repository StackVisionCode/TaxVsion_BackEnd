import type { FastifyInstance } from 'fastify';
import { z } from 'zod';
import {
  changeQuotaPolicyMode,
  getQuotaPolicy,
  listQuotaPolicyChanges,
  type QuotaPolicyResponse,
} from '../../../application/use-cases/communication-quota-policy-use-cases.js';
import { CommunicationQuotaPolicyErrorCodes } from '../../../domain/usage/communication-quota-policy.js';
import { QuotaEnforcementModes } from '../../../domain/usage/quota-enforcement-mode.js';
import { PlatformPermissions } from '../../../domain/shared/permissions.js';
import { errorBody } from '../../../domain/shared/result.js';
import type { AppContainer } from '../../../infrastructure/container.js';
import { requirePlatformPermission } from '../require-platform-permission.js';
import { operatorOf } from '../platform-operator-of.js';

const ChangeBody = z.object({
  mode: z.enum(QuotaEnforcementModes),
  reason: z.string().max(2000).nullable().optional(),
  // Opcional: grabación o transcripción con su propio modo.
  key: z.string().max(100).nullable().optional(),
});
const HistoryQuery = z.object({ take: z.coerce.number().int().min(1).max(200).default(50) });

const UNAUTHENTICATED = { code: 'Auth.Unauthenticated', message: 'Authentication required.' };

const CONFLICT_CODES: ReadonlySet<string> = new Set([
  CommunicationQuotaPolicyErrorCodes.NoChange,
  CommunicationQuotaPolicyErrorCodes.ConcurrencyConflict,
]);

/** Modo general, o el de grabación o transcripción cuando el cambio fue de esa clave. */
function modeOf(policy: QuotaPolicyResponse, key: string | null): object {
  if (!key) return { mode: policy.mode };
  return { key, mode: (policy.keyModes as Readonly<Record<string, string>>)[key] ?? null };
}

/** Interruptor de las cuotas del libro (Off/Measure/Enforce). Solo PlatformAdmin; quien cambia sale del JWT. */
export async function registerQuotaPolicyRoutes(
  app: FastifyInstance,
  container: Pick<
    AppContainer,
    'userPermissions' | 'quotaPolicies' | 'quotaMode' | 'quotaModeAnnouncer' | 'operatorAudit'
  >,
): Promise<void> {
  app.get('/communication/admin/quota-policy', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send(UNAUTHENTICATED);
    const denied = await requirePlatformPermission(principal, PlatformPermissions.ConfigRead, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    return reply.send(await getQuotaPolicy(container));
  });

  app.get('/communication/admin/quota-policy/history', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send(UNAUTHENTICATED);
    const denied = await requirePlatformPermission(principal, PlatformPermissions.ConfigRead, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const query = HistoryQuery.safeParse(request.query);
    if (!query.success) return reply.code(400).send({ code: 'QuotaPolicy.InvalidQuery', message: 'take must be 1-200.' });
    return reply.send(await listQuotaPolicyChanges(query.data.take, container));
  });

  app.put('/communication/admin/quota-policy', { preHandler: [app.authenticate] }, async (request, reply) => {
    const principal = request.principal;
    if (!principal) return reply.code(401).send(UNAUTHENTICATED);
    const denied = await requirePlatformPermission(principal, PlatformPermissions.QuotaPolicyManage, container);
    if (denied) return reply.code(denied.status).send(denied.body);
    const body = ChangeBody.safeParse(request.body);
    if (!body.success) {
      return reply
        .code(400)
        .send({ code: 'QuotaPolicy.InvalidMode', message: `mode must be one of ${QuotaEnforcementModes.join(', ')}.` });
    }
    const key = body.data.key ?? null;
    const before = await getQuotaPolicy(container);
    const result = await changeQuotaPolicyMode(
      { mode: body.data.mode, reason: body.data.reason, actorUserId: principal.userId, key: body.data.key },
      container,
    );
    if (!result.isSuccess) return reply.code(CONFLICT_CODES.has(result.error.code) ? 409 : 400).send(errorBody(result.error));
    await container.operatorAudit.record(operatorOf(request, principal), {
      action: 'communication.quota_policy_changed',
      resourceType: 'CommunicationQuotaPolicy',
      resourceId: key ?? 'global',
      reason: body.data.reason ?? null,
      before: modeOf(before, key),
      after: modeOf(result.value, key),
    });
    return reply.send(result.value);
  });
}
