import Fastify from 'fastify';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { registerAuthPlugin } from '../../src/api/http/plugins/auth.plugin.js';
import { registerOfficeExportRoutes } from '../../src/api/http/routes/office-export.route.js';
import type {
  OfficeChatConversation,
  OfficeChatExportReader,
  OfficeChatMessage,
} from '../../src/application/ports/office-chat-export-reader.js';
import {
  OFFICE_CHAT_EXPORT_MAX_MESSAGES,
  exportOfficeConversations,
  type OfficeChatExportAuditEntry,
} from '../../src/application/use-cases/export-office-conversations.js';
import {
  CLOSED_TENANT_EXPORT_ROUTES,
  isBlockedOfficeExportToken,
  isClosedTenantExportRoute,
} from '../../src/domain/shared/closed-tenant-export.js';
import { CommunicationPermissions, configureModuleGate } from '../../src/domain/shared/permissions.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { HttpRateLimiter } from '../../src/infrastructure/redis/http-rate-limiter.js';

const EXPORT_ROUTE = '/communication/exports/conversations';

// El token de prueba dice qué marca y qué actor trae.
vi.mock('../../src/infrastructure/jwks/jwt-verifier.js', () => ({
  UnauthorizedError: class UnauthorizedError extends Error {
    code = 'Auth.InvalidToken';
  },
  verifyAccessToken: async (token: string) => ({
    userId: 'user-1',
    tenantId: 'tenant-1',
    actorType: token.startsWith('employee') ? 'TenantEmployee' : 'TenantAdmin',
    permissions: [],
    permissionVersion: 1,
    raw: token.endsWith('export-only')
      ? { tenant_access: 'export_only', export_release: 'granted' }
      : token.endsWith('blocked')
        ? { office_export: 'blocked' }
        : {},
  }),
}));

const limiter = {
  allow: async () => ({ allowed: true, retryAfterSeconds: 0 }),
} as unknown as HttpRateLimiter;

const conversations: OfficeChatConversation[] = [
  {
    id: 'c-1',
    kind: 'Group',
    title: '=Team, "north"',
    isArchived: false,
    createdAtUtc: new Date('2026-01-01T00:00:00Z'),
    participantNames: ['Ana', 'Luis'],
  },
];

const messages: OfficeChatMessage[] = [
  {
    id: 'm-1',
    conversationId: 'c-1',
    senderId: 'u-1',
    senderDisplayName: 'Ana',
    kind: 'Text',
    body: 'Hello,\nworld',
    attachmentFileId: null,
    replyToMessageId: null,
    isEdited: true,
    isDeleted: false,
    createdAtUtc: new Date('2026-01-02T10:00:00.123Z'),
  },
  {
    id: 'm-2',
    conversationId: 'c-1',
    senderId: 'u-2',
    senderDisplayName: 'Luis',
    kind: 'Attachment',
    body: 'secret',
    attachmentFileId: 'f-1',
    replyToMessageId: 'm-1',
    isEdited: false,
    isDeleted: true,
    createdAtUtc: new Date('2026-01-02T11:00:00Z'),
  },
];

function reader(count = messages.length): OfficeChatExportReader {
  return {
    countMessages: async () => count,
    listConversations: async () => conversations,
    listMessages: async (_tenant, skip, take) => messages.slice(skip, skip + take),
  };
}

/** Proyección que concede el permiso del chat. */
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
  officeChatExport: reader(),
} as unknown as AppContainer;

async function buildApp() {
  const app = Fastify();
  await app.register(registerAuthPlugin, {
    httpRateLimiter: limiter,
    userRateLimit: { maxPerWindow: 600, windowSeconds: 60 },
  });
  await registerOfficeExportRoutes(app, container);
  await app.ready();
  return app;
}

const post = (app: Awaited<ReturnType<typeof buildApp>>, token: string) =>
  app.inject({ method: 'POST', url: EXPORT_ROUTE, headers: { authorization: `Bearer ${token}` } });

/**
 * CP-08 (D-45): la oficina cerrada (token de solo exportación) o bloqueada (marca `office_export=blocked` del
 * TenantAdmin) baja todo su chat en un CSV desde la pantalla de bloqueo.
 */
describe('OfficeChatExport', () => {
  afterEach(() => configureModuleGate(undefined));

  it('Export_route_is_in_the_inventory', () => {
    expect(CLOSED_TENANT_EXPORT_ROUTES).toContainEqual(['POST', EXPORT_ROUTE]);
    expect(isClosedTenantExportRoute('POST', EXPORT_ROUTE)).toBe(true);
    expect(isClosedTenantExportRoute('GET', EXPORT_ROUTE)).toBe(false);
  });

  it('Blocked_office_mark_counts_only_for_the_tenant_admin', () => {
    expect(isBlockedOfficeExportToken({ office_export: 'blocked' }, 'TenantAdmin')).toBe(true);
    expect(isBlockedOfficeExportToken({ office_export: 'blocked' }, 'TenantEmployee')).toBe(false);
    expect(isBlockedOfficeExportToken({}, 'TenantAdmin')).toBe(false);
    expect(isBlockedOfficeExportToken(undefined, 'TenantAdmin')).toBe(false);
  });

  it('Closed_or_blocked_office_downloads_the_chat_without_modules', async () => {
    configureModuleGate(async () => ({ denied: true, module: 'comms' }));
    const app = await buildApp();

    for (const token of ['admin-export-only', 'admin-blocked']) {
      const response = await post(app, token);
      expect(response.statusCode).toBe(200);
      expect(response.headers['content-type']).toContain('text/csv');
      expect(response.headers['content-disposition']).toMatch(/attachment; filename="chat-\d{8}\.csv"/);
      expect(response.body).toContain('Conversation ID,Conversation type');
    }
  });

  it('Without_the_mark_the_module_gate_decides', async () => {
    configureModuleGate(async () => ({ denied: true, module: 'comms' }));
    const app = await buildApp();

    const response = await post(app, 'admin-normal');

    expect(response.statusCode).toBe(403);
    expect(response.json()).toMatchObject({ code: 'Authz.ModuleUnavailable' });
  });

  it('Only_the_tenant_admin_exports', async () => {
    const app = await buildApp();

    const response = await post(app, 'employee-normal');

    expect(response.statusCode).toBe(403);
  });

  it('Writes_every_message_with_safe_cells', async () => {
    const audits: OfficeChatExportAuditEntry[] = [];
    const result = await exportOfficeConversations(
      {
        tenantId: 'tenant-1',
        userId: 'user-1',
        correlationId: 'corr-1',
        now: new Date('2026-12-11T00:00:00Z'),
      },
      { officeChatExport: reader(), audit: (entry) => audits.push(entry) },
    );

    expect(result.isSuccess).toBe(true);
    if (!result.isSuccess) return;
    const csv = result.value.content;
    expect(result.value.fileName).toBe('chat-20261211.csv');
    expect(csv.startsWith('﻿Conversation ID,')).toBe(true);
    expect(csv).toContain(
      `c-1,Group,"'=Team, ""north""",Ana; Luis,no,m-1,2026-01-02T10:00:00Z,u-1,Ana,Text,"Hello,\nworld",,,yes,no\r\n`,
    );
    // Un mensaje borrado no saca su texto ni su adjunto.
    expect(csv).toContain('m-2,2026-01-02T11:00:00Z,u-2,Luis,Attachment,,,m-1,no,yes\r\n');
    expect(csv).not.toContain('secret');
    expect(audits).toEqual([
      {
        export: 'communication.conversations',
        tenantId: 'tenant-1',
        userId: 'user-1',
        outcome: 'granted',
        rows: 2,
        correlationId: 'corr-1',
      },
    ]);
  });

  it('Refuses_an_export_above_the_cap', async () => {
    const audits: OfficeChatExportAuditEntry[] = [];
    const result = await exportOfficeConversations(
      { tenantId: 'tenant-1', userId: 'user-1', correlationId: 'corr-1' },
      { officeChatExport: reader(OFFICE_CHAT_EXPORT_MAX_MESSAGES + 1), audit: (entry) => audits.push(entry) },
    );

    expect(result.isSuccess).toBe(false);
    expect(audits[0]?.outcome).toBe('denied.too_large');
  });
});
