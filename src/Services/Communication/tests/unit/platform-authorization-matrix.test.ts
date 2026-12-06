import Fastify, { type FastifyInstance, type FastifyReply, type FastifyRequest } from 'fastify';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import {
  CommunicationPermissions,
  PlatformPermissions,
  configurePlatformBypass,
} from '../../src/domain/shared/permissions.js';
import { registerQuotaPolicyRoutes } from '../../src/api/http/routes/quota-policy.route.js';
import { registerAdminSettingsRoutes } from '../../src/api/http/routes/admin-settings.route.js';
import { registerAdminAnalyticsRoutes } from '../../src/api/http/routes/admin-analytics.route.js';
import { registerAdminRecordingOperationsRoutes } from '../../src/api/http/routes/admin-recording-operations.route.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import type { UserPermissionsProjectionSnapshot } from '../../src/application/ports/user-permissions-projection-repository.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';
import { defined } from '../helpers/defined.js';

// V2-F9-L02: tabla BOLA/BFLA de las rutas Node de plataforma. Descubre cada ruta /communication/admin registrada,
// evalúa la autorización real (requirePlatformPermission + proyección + «pasa todo» en Enforce) y pide cada ruta como
// operador sin permisos (403), operador con todos (pasa la autorización), admin de oficina con todos (403) y anónimo (401).
const ADMIN_PREFIX = '/communication/admin';
const REACHED = 299;
const ALL_CODES = [...Object.values(PlatformPermissions), ...Object.values(CommunicationPermissions)];

const snapshots: UserPermissionsProjectionSnapshot[] = [];
const projection = createFakeProjectionRepository(snapshots);

// Dependencia de mentira: se puede capturar al registrar, pero usarla significa que la autorización ya pasó.
function reached(): unknown {
  return new Proxy(() => undefined, {
    get: (_target, key) => (key === 'then' ? undefined : reached()),
    apply: () => {
      throw new Error('matrix-reached');
    },
  });
}

// Contenedor que solo tiene la proyección de permisos de verdad.
const container = new Proxy({ userPermissions: projection } as Record<string | symbol, unknown>, {
  get: (target, key) => (key in target ? target[key] : key === 'then' ? undefined : reached()),
}) as unknown as AppContainer;

function principalFor(actorType: string, permissions: readonly string[]): string {
  const userId = randomUUID();
  void projection.upsert(fakeSnapshot({ userId, actorType, permissions: [...permissions] }));
  return `${actorType}:${userId}`;
}

async function buildApp(): Promise<{ app: FastifyInstance; routes: Array<{ method: string; url: string }> }> {
  const app = Fastify();
  const routes: Array<{ method: string; url: string }> = [];
  app.addHook('onRoute', (route) => {
    const methods = Array.isArray(route.method) ? route.method : [route.method];
    for (const method of methods)
      if (method !== 'HEAD' && route.url.startsWith(ADMIN_PREFIX)) routes.push({ method, url: route.url });
  });
  app.decorate('authenticate', async (request: FastifyRequest, reply: FastifyReply) => {
    const header = request.headers['x-matrix-principal'];
    if (typeof header !== 'string') return reply.code(401).send({ code: 'Auth.Unauthorized' });
    const [actorType, userId] = header.split(':');
    const principal: AuthenticatedPrincipal = {
      userId: defined(userId),
      tenantId: randomUUID(),
      actorType: defined(actorType),
      permissions: [],
      permissionVersion: 1,
      sessionId: undefined,
      jti: undefined,
      raw: {},
    };
    request.principal = principal;
  });
  app.setErrorHandler((error: Error, _request, reply) =>
    error.message === 'matrix-reached'
      ? reply.code(REACHED).send()
      : reply.code(500).send({ message: error.message }),
  );
  await registerQuotaPolicyRoutes(app, container);
  await registerAdminSettingsRoutes(app, container);
  await registerAdminAnalyticsRoutes(app, container, {
    defaultRangeDays: 30,
    maxRangeDays: 90,
    tenantsMaxLimit: 100,
    grafanaUrl: null,
  });
  await registerAdminRecordingOperationsRoutes(app, container);
  await app.ready();
  return { app, routes };
}

function concreteUrl(url: string): string {
  return url.replace(/:(\w+)/g, (_m, name: string) => (name === 'scope' ? 'Call' : randomUUID()));
}

function adminRoutesInSource(): number {
  const dir = join(process.cwd(), 'src', 'api', 'http', 'routes');
  const pattern = /app\.(get|post|put|patch|delete)\(\s*['"`]\/communication\/admin/g;
  return readdirSync(dir)
    .filter((file) => file.endsWith('.ts'))
    .reduce((total, file) => total + (readFileSync(join(dir, file), 'utf8').match(pattern)?.length ?? 0), 0);
}

interface Row {
  route: string;
  without: number;
  withAll: number;
  office: number;
  anonymous: number;
}

const rows: Row[] = [];

describe('PlatformAuthorizationMatrix (Communication)', () => {
  let app: FastifyInstance;
  let routes: Array<{ method: string; url: string }>;

  beforeAll(async () => {
    configurePlatformBypass({ current: async () => 'Enforce', recordWouldDeny: () => {} });
    ({ app, routes } = await buildApp());
    const send = async (method: string, url: string, principal: string | null) =>
      (
        await app.inject({
          method: method as 'GET',
          url,
          headers: principal ? { 'x-matrix-principal': principal } : {},
          ...(method === 'GET' || method === 'DELETE' ? {} : { payload: {} }),
        })
      ).statusCode;
    for (const route of routes) {
      const url = concreteUrl(route.url);
      rows.push({
        route: `${route.method} ${route.url}`,
        without: await send(route.method, url, principalFor('PlatformAdmin', [])),
        withAll: await send(route.method, url, principalFor('PlatformAdmin', ALL_CODES)),
        office: await send(route.method, url, principalFor('TenantAdmin', ALL_CODES)),
        anonymous: await send(route.method, url, null),
      });
    }
  });

  afterAll(async () => {
    configurePlatformBypass(undefined);
    await app.close();
  });

  it('discovers every admin route written in the source', () => {
    expect(rows.length).toBeGreaterThan(0);
    expect(rows.length).toBe(adminRoutesInSource());
  });

  it('an operator without the permission gets 403 on every admin route', () => {
    expect(rows.filter((r) => r.without !== 403).map((r) => `${r.route} → ${r.without}`)).toEqual([]);
  });

  it('an operator with the permission passes authorization on every admin route', () => {
    expect(
      rows.filter((r) => r.withAll === 401 || r.withAll === 403).map((r) => `${r.route} → ${r.withAll}`),
    ).toEqual([]);
  });

  it('an office admin holding every code gets 403 on every admin route', () => {
    expect(rows.filter((r) => r.office !== 403).map((r) => `${r.route} → ${r.office}`)).toEqual([]);
  });

  it('anonymous gets 401 on every admin route', () => {
    expect(rows.filter((r) => r.anonymous !== 401).map((r) => `${r.route} → ${r.anonymous}`)).toEqual([]);
  });
});
