import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { registerQuotaPolicyRoutes } from '../../src/api/http/routes/quota-policy.route.js';
import { CachedQuotaModeReader } from '../../src/application/services/cached-quota-mode-reader.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import { createFakeProjectionRepository, fakeSnapshot } from '../helpers/fake-user-permissions-projection-repository.js';
import { InMemoryQuotaPolicyRepository } from '../helpers/in-memory-quota-policy-repository.js';

const URL = '/communication/admin/quota-policy';

async function call(actorType: string, method: 'GET' | 'PUT', url: string, body?: object) {
  const principal: AuthenticatedPrincipal = {
    userId: randomUUID(),
    tenantId: randomUUID(),
    actorType,
    permissions: [],
    permissionVersion: 1,
    sessionId: undefined,
    jti: undefined,
    raw: {},
  };
  const quotaPolicies = new InMemoryQuotaPolicyRepository();
  const quotaMode = new CachedQuotaModeReader(quotaPolicies);
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({ userId: principal.userId, permissions: ['communication.platform.manage'], actorType }),
    ]),
    quotaPolicies,
    quotaMode,
    operatorAudit: { record: async () => undefined },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  await registerQuotaPolicyRoutes(app, container);
  await app.ready();
  const response = await app.inject({ method, url, ...(body ? { payload: body } : {}) });
  await app.close();
  return { response, quotaPolicies, quotaMode, principal };
}

describe('quota policy routes', () => {
  it('PlatformAdmin reads the default policy: Measure, never changed', async () => {
    const { response } = await call('PlatformAdmin', 'GET', URL);

    expect(response.statusCode).toBe(200);
    expect(response.json()).toMatchObject({ mode: 'Measure', updatedAtUtc: null, updatedBy: null });
  });

  it('PlatformAdmin changes the mode with a reason; the actor comes from the JWT', async () => {
    const { response, quotaPolicies, quotaMode, principal } = await call('PlatformAdmin', 'PUT', URL, {
      mode: 'Enforce',
      reason: 'Plans are live',
    });

    expect(response.statusCode).toBe(200);
    expect(response.json()).toMatchObject({ mode: 'Enforce', updatedBy: principal.userId });
    expect(quotaPolicies.changes).toMatchObject([{ before: 'Measure', after: 'Enforce', changedByUserId: principal.userId }]);
    expect(await quotaMode.current()).toBe('Enforce');
  });

  it('without a reason it answers 400 and saves nothing', async () => {
    const { response, quotaPolicies } = await call('PlatformAdmin', 'PUT', URL, { mode: 'Off', reason: '' });

    expect(response.statusCode).toBe(400);
    expect(response.json().code).toBe('QuotaPolicy.ReasonRequired');
    expect(quotaPolicies.row).toBeNull();
  });

  it('an unknown mode answers 400', async () => {
    const { response } = await call('PlatformAdmin', 'PUT', URL, { mode: 'Sometimes', reason: 'x' });

    expect(response.statusCode).toBe(400);
  });

  it('the current mode again answers 409', async () => {
    const { response } = await call('PlatformAdmin', 'PUT', URL, { mode: 'Measure', reason: 'Same' });

    expect(response.statusCode).toBe(409);
    expect(response.json().code).toBe('QuotaPolicy.NoChange');
  });

  it('PlatformAdmin reads the history', async () => {
    const { response } = await call('PlatformAdmin', 'GET', `${URL}/history?take=10`);

    expect(response.statusCode).toBe(200);
    expect(response.json()).toEqual([]);
  });

  it.each([
    ['TenantAdmin', 'GET', URL],
    ['TenantAdmin', 'PUT', URL],
    ['TenantEmployee', 'GET', `${URL}/history`],
  ] as const)('%s cannot use %s %s', async (actorType, method, url) => {
    const { response, quotaPolicies } = await call(actorType, method, url, { mode: 'Off', reason: 'x' });

    expect(response.statusCode).toBe(403);
    expect(response.json().code).toBe('Auth.PlatformOnly');
    expect(quotaPolicies.row).toBeNull();
  });
});
