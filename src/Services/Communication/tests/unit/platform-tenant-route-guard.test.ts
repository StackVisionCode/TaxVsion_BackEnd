import Fastify, { type FastifyInstance, type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import type { TenantTimeZoneStore } from '../../src/application/ports/tenant-time-zone-store.js';

// El permiso pasa: aquí solo se prueba la oficina de la ruta.
vi.mock('../../src/api/http/require-platform-permission.js', () => ({
  requirePlatformPermission: vi.fn(async () => null),
}));
const useCases = vi.hoisted(() => ({
  getTenantConstraints: vi.fn(async (tenantId: string) => ({ tenantId })),
  updateTenantConstraints: vi.fn(async (input: { tenantId: string }) => ({
    isSuccess: true,
    value: { tenantId: input.tenantId, changes: [] },
  })),
}));
vi.mock('../../src/application/use-cases/tenant-constraints-use-cases.js', () => useCases);

const { requireCustomerTenant } = await import('../../src/api/http/require-customer-tenant.js');
const { registerAdminSettingsRoutes } = await import('../../src/api/http/routes/admin-settings.route.js');

const PLATFORM_TENANT_ID = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const CUSTOMER = randomUUID();

function storeWith(...known: string[]): Pick<AppContainer, 'tenantTimeZones'> {
  const tenantTimeZones: TenantTimeZoneStore = {
    find: async (tenantId) =>
      known.includes(tenantId)
        ? { tenantId, timeZoneId: 'America/New_York', sourceVersion: null, sourceUpdatedAtUtc: new Date() }
        : null,
    save: async () => undefined,
  };
  return { tenantTimeZones };
}

describe('requireCustomerTenant', () => {
  it('rejects the platform tenant', async () => {
    const denied = await requireCustomerTenant(PLATFORM_TENANT_ID, storeWith(PLATFORM_TENANT_ID));
    expect(denied?.status).toBe(404);
  });

  it('rejects an unknown tenant', async () => {
    const denied = await requireCustomerTenant(randomUUID(), storeWith(CUSTOMER));
    expect(denied?.status).toBe(404);
  });

  it('allows a customer tenant', async () => {
    expect(await requireCustomerTenant(CUSTOMER, storeWith(CUSTOMER))).toBeNull();
  });

  it('answers the platform and an unknown tenant the same way', async () => {
    const platform = await requireCustomerTenant(
      PLATFORM_TENANT_ID.toUpperCase(),
      storeWith(PLATFORM_TENANT_ID),
    );
    const unknown = await requireCustomerTenant(randomUUID(), storeWith());
    expect(platform).toEqual(unknown);
  });
});

describe('communication admin tenant constraints routes', () => {
  let app: FastifyInstance;

  const principal: AuthenticatedPrincipal = {
    userId: randomUUID(),
    tenantId: PLATFORM_TENANT_ID,
    actorType: 'PlatformAdmin',
    permissions: [],
    permissionVersion: 1,
    sessionId: undefined,
    jti: undefined,
    raw: {},
  };

  beforeAll(async () => {
    app = Fastify();
    app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
      request.principal = principal;
    });
    const container = {
      ...storeWith(CUSTOMER, PLATFORM_TENANT_ID),
      operatorAudit: { record: vi.fn(async () => undefined) },
    } as unknown as AppContainer;
    await registerAdminSettingsRoutes(app, container);
    await app.ready();
  });

  afterAll(async () => {
    await app.close();
  });

  it.each(['GET', 'PUT'] as const)('%s rejects the platform tenant with 404', async (method) => {
    useCases.getTenantConstraints.mockClear();
    useCases.updateTenantConstraints.mockClear();
    const response = await app.inject({
      method,
      url: `/communication/admin/tenants/${PLATFORM_TENANT_ID}/constraints`,
      ...(method === 'PUT' ? { payload: {} } : {}),
    });
    expect(response.statusCode).toBe(404);
    expect(useCases.getTenantConstraints).not.toHaveBeenCalled();
    expect(useCases.updateTenantConstraints).not.toHaveBeenCalled();
  });

  it.each(['GET', 'PUT'] as const)('%s rejects an unknown tenant with 404', async (method) => {
    const response = await app.inject({
      method,
      url: `/communication/admin/tenants/${randomUUID()}/constraints`,
      ...(method === 'PUT' ? { payload: {} } : {}),
    });
    expect(response.statusCode).toBe(404);
  });

  it.each(['GET', 'PUT'] as const)('%s allows a customer tenant', async (method) => {
    const response = await app.inject({
      method,
      url: `/communication/admin/tenants/${CUSTOMER}/constraints`,
      ...(method === 'PUT' ? { payload: {} } : {}),
    });
    expect(response.statusCode).toBe(200);
  });
});
