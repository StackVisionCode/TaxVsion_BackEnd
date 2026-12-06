import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { registerNotificationRoutes } from '../../src/api/http/routes/notifications.route.js';
import { configurePlatformBypass } from '../../src/domain/shared/permissions.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import { registerHttpErrorHandler } from '../../src/infrastructure/http/http-error-handler.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const u = () => randomUUID();

interface Caller {
  readonly tenantId: string;
  readonly actorType: string;
  readonly permissions: readonly string[];
  readonly isActive?: boolean;
  readonly raw?: Record<string, unknown>;
}

// Token de la consola: operador de la oficina de plataforma con superficie y aplicación de consola.
const consoleRaw = { session_surface: 'platform_console', app: 'platform_console' };

async function call(caller: Caller, method: 'GET' | 'POST', url: string, payload?: object) {
  const userId = u();
  const principal: AuthenticatedPrincipal = {
    userId,
    tenantId: caller.tenantId,
    actorType: caller.actorType,
    permissions: [],
    permissionVersion: 1,
    sessionId: undefined,
    jti: undefined,
    raw: caller.raw ?? {},
  };
  const notifications = {
    listForUser: vi.fn(async () => []),
    countForUser: vi.fn(async () => 0),
    countUnread: vi.fn(async () => 4),
    listSinceForUser: vi.fn(async () => []),
    markManyRead: vi.fn(async () => ({ markedCount: 1, unreadCount: 3 })),
  };
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({
        userId,
        tenantId: caller.tenantId,
        actorType: caller.actorType,
        permissions: [...caller.permissions],
        isActive: caller.isActive ?? true,
      }),
    ]),
    platform: { getPlatformTenantId: () => PLATFORM },
    notifications,
    httpRateLimiter: { allow: vi.fn(async () => ({ allowed: true, retryAfterSeconds: 0 })) },
    emitter: { emitToUser: vi.fn() },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  registerHttpErrorHandler(app);
  await registerNotificationRoutes(app, container);
  await app.ready();
  const response = await app.inject({ method, url, ...(payload ? { payload } : {}) });
  await app.close();
  return { response, notifications, userId };
}

const consoleOperator = (overrides: Partial<Caller> = {}): Caller => ({
  tenantId: PLATFORM,
  actorType: 'PlatformAdmin',
  // Un operador solo recibe permisos de plataforma: nunca `communication.notification.read`.
  permissions: ['communication.support.agent'],
  raw: consoleRaw,
  ...overrides,
});

beforeEach(() => {
  // El operador se evalúa como cualquier usuario (modo al que va la plataforma).
  configurePlatformBypass({ current: async () => 'Enforce', recordWouldDeny: () => undefined });
});

afterEach(() => {
  configurePlatformBypass(undefined);
});

describe('/communication/notifications with the platform console token', () => {
  it('notifications accept console token', async () => {
    const { response, notifications, userId } = await call(consoleOperator(), 'GET', '/communication/notifications');

    expect(response.statusCode).toBe(200);
    expect(notifications.listForUser).toHaveBeenCalledWith(expect.objectContaining({ tenantId: PLATFORM, userId }));
  });

  it('the console token reads its unread count and marks its own rows read', async () => {
    const count = await call(consoleOperator(), 'GET', '/communication/notifications/unread-count');
    expect(count.response.statusCode).toBe(200);
    expect(count.response.json()).toMatchObject({ count: 4 });

    const marked = await call(consoleOperator(), 'POST', '/communication/notifications/mark-many-read', { ids: [u()] });
    expect(marked.response.statusCode).toBe(200);
  });

  it('an inactive operator is still turned away', async () => {
    const { response } = await call(consoleOperator({ isActive: false }), 'GET', '/communication/notifications');

    expect(response.statusCode).toBe(403);
    expect(response.json().code).toBe('Auth.UserInactive');
  });

  it('an operator outside the platform office keeps needing the permission', async () => {
    const { response } = await call(consoleOperator({ tenantId: u() }), 'GET', '/communication/notifications');

    expect(response.statusCode).toBe(403);
  });

  it('office staff without communication.notification.read keeps getting 403', async () => {
    const { response } = await call(
      { tenantId: u(), actorType: 'TenantEmployee', permissions: [] },
      'GET',
      '/communication/notifications',
    );

    expect(response.statusCode).toBe(403);
  });
});
