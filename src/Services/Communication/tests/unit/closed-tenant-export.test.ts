import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import Fastify from 'fastify';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { registerAuthPlugin } from '../../src/api/http/plugins/auth.plugin.js';
import { requirePermission } from '../../src/api/http/plugins/require-permission.js';
import {
  CLOSED_TENANT_EXPORT_ROUTES,
  TENANT_EXPORT_ONLY_CODE,
  EXPORT_RELEASE_REQUIRED_CODE,
  isBillingBlockedToken,
  isExportOnlyToken,
} from '../../src/domain/shared/closed-tenant-export.js';
import { CommunicationPermissions, configureModuleGate } from '../../src/domain/shared/permissions.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { HttpRateLimiter } from '../../src/infrastructure/redis/http-rate-limiter.js';

const EXPORT_ROUTE = '/communication/conversations/:id/attachments/:fileId/download-url';

vi.mock('../../src/infrastructure/jwks/jwt-verifier.js', () => ({
  UnauthorizedError: class UnauthorizedError extends Error {
    code = 'Auth.InvalidToken';
  },
  verifyAccessToken: async (token: string) => ({
    userId: 'user-1',
    tenantId: 'tenant-1',
    actorType: 'TenantAdmin',
    permissions: [],
    permissionVersion: 1,
    raw: token.startsWith('export-only')
      ? { tenant_access: 'export_only', ...(token === 'export-only-released' ? { export_release: 'granted' } : {}) }
      : {},
  }),
}));

const limiter = { allow: async () => ({ allowed: true, retryAfterSeconds: 0 }) } as unknown as HttpRateLimiter;

/** Proyeccion que concede el permiso del adjunto. */
const container = {
  userPermissions: {
    async findByUserId(userId: string) {
      return {
        userId,
        tenantId: 'tenant-1',
        permissions: [CommunicationPermissions.ChatReply],
        permissionVersion: 1,
        roleIds: [],
        actorType: 'TenantAdmin',
        isActive: true,
        updatedAtUtc: new Date(),
      };
    },
  },
} as unknown as AppContainer;

async function buildApp() {
  const app = Fastify();
  await app.register(registerAuthPlugin, { httpRateLimiter: limiter, userRateLimit: { maxPerWindow: 600, windowSeconds: 60 } });
  app.post(
    EXPORT_ROUTE,
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatReply)] },
    async () => ({ url: 'signed' }),
  );
  app.get(
    '/communication/conversations',
    { preHandler: [app.authenticate, requirePermission(container, CommunicationPermissions.ChatReply)] },
    async () => ({ items: [] }),
  );
  await app.ready();
  return app;
}

const call = (app: Awaited<ReturnType<typeof buildApp>>, method: 'GET' | 'POST', url: string, token: string) =>
  app.inject({ method, url, headers: { authorization: `Bearer ${token}` } });

/**
 * V2-F5-L12 — segunda barrera del token de solo exportacion de una oficina cerrada: Communication solo lo acepta
 * en la URL de un adjunto del chat, aunque la oficina ya no tenga modulos. Todo lo demas responde 403
 * `Tenant.ExportOnly`. Un token sin la marca no cambia en nada.
 */
describe('ClosedTenantExport', () => {
  // Cada caso arma su gate: oficina cerrada = el plan ya no trae ningun modulo.
  afterEach(() => configureModuleGate(undefined));

  it('Export_route_works_without_modules', async () => {
    configureModuleGate(async () => ({ denied: true, module: 'comms' }));
    const app = await buildApp();

    const response = await call(app, 'POST', '/communication/conversations/c-1/attachments/f-1/download-url', 'export-only-released');

    expect(response.statusCode).toBe(200);
  });

  it('Without_the_release_nothing_is_downloaded', async () => {
    const app = await buildApp();

    const response = await call(app, 'POST', '/communication/conversations/c-1/attachments/f-1/download-url', 'export-only');

    expect(response.statusCode).toBe(403);
    expect(response.json()).toMatchObject({ code: EXPORT_RELEASE_REQUIRED_CODE });
  });

  it('Other_routes_are_rejected', async () => {
    configureModuleGate(async () => ({ denied: true, module: 'comms' }));
    const app = await buildApp();

    const response = await call(app, 'GET', '/communication/conversations', 'export-only');

    expect(response.statusCode).toBe(403);
    expect(response.json()).toMatchObject({ code: TENANT_EXPORT_ONLY_CODE });
  });

  it('Active_office_tokens_are_unaffected', async () => {
    configureModuleGate(async () => ({ denied: true, module: 'comms' }));
    const app = await buildApp();

    // Sin la marca, el gate de modulo decide como siempre, tambien en la ruta de exportacion.
    const exportRoute = await call(app, 'POST', '/communication/conversations/c-1/attachments/f-1/download-url', 'normal');
    expect(exportRoute.statusCode).toBe(403);
    expect(exportRoute.json()).toMatchObject({ code: 'Authz.ModuleUnavailable' });

    configureModuleGate(undefined);
    const other = await call(app, 'GET', '/communication/conversations', 'normal');
    expect(other.statusCode).toBe(200);
  });

  it('Allowed_routes_match_the_inventory', () => {
    const source = readFileSync(
      fileURLToPath(
        new URL('../../../../BuildingBlocks/ActorTypeAuthorization/ClosedTenantExportAccess.cs', import.meta.url),
      ),
      'utf8',
    );
    const inventory = [...source.matchAll(/\("(\w+)", "(\/communication\/[^"]+)"\)/g)].map(
      ([, method, path]) => [method, (path ?? '').replace(/\{(\w+)\}/g, ':$1')] as const,
    );

    expect(CLOSED_TENANT_EXPORT_ROUTES).toEqual(inventory);
  });

  it('reads the mark from the token', () => {
    expect(isExportOnlyToken({ tenant_access: 'export_only' })).toBe(true);
    expect(isExportOnlyToken({ tenant_access: 'full' })).toBe(false);
    expect(isExportOnlyToken({})).toBe(false);
    expect(isExportOnlyToken(undefined)).toBe(false);
    expect(isBillingBlockedToken({ office_access: 'billing_blocked' })).toBe(true);
    expect(isBillingBlockedToken({})).toBe(false);
  });
});
