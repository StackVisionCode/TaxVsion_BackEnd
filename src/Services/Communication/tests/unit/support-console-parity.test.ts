import Fastify, { type FastifyReply, type FastifyRequest } from 'fastify';
import { randomUUID } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { registerSupportRoutes } from '../../src/api/http/routes/support.route.js';
import { configurePlatformBypass } from '../../src/domain/shared/permissions.js';
import { Result } from '../../src/domain/shared/result.js';
import { SupportTicket, type SupportTicketSnapshot } from '../../src/domain/support/support-ticket.js';
import type { SupportTicketAgentFilters } from '../../src/application/ports/support-ticket-repository.js';
import type { AppContainer } from '../../src/infrastructure/container.js';
import type { AuthenticatedPrincipal } from '../../src/infrastructure/jwks/jwt-verifier.js';
import { registerHttpErrorHandler } from '../../src/infrastructure/http/http-error-handler.js';
import {
  createFakeProjectionRepository,
  fakeSnapshot,
} from '../helpers/fake-user-permissions-projection-repository.js';

const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const AGENT = 'communication.support.agent';
const SUPERVISE = 'platform.support.supervise';
const u = () => randomUUID();

interface Recorded {
  readonly operator: { userId: string; ip?: string | null };
  readonly action: Record<string, unknown>;
}

function ticketOf(overrides: Partial<SupportTicketSnapshot> = {}): SupportTicket {
  const now = new Date('2026-12-01T00:00:00.000Z');
  return SupportTicket.rehydrate({
    id: u(),
    tenantId: u(),
    agentTenantId: PLATFORM,
    openedByUserId: u(),
    assignedAgentId: u(),
    conversationId: u(),
    subject: 'Unable to upload a document',
    category: 'Technical',
    priority: 'High',
    status: 'Claimed',
    openedAtUtc: now,
    claimedAtUtc: now,
    resolvedAtUtc: null,
    closedAtUtc: null,
    updatedAtUtc: now,
    ...overrides,
  });
}

// Mismas reglas que el repositorio Prisma: oficina de agentes, visibilidad del agente y filtros.
function visible(
  ticket: SupportTicketSnapshot,
  input: {
    visibleToAgentUserId?: string | null | undefined;
    assignedAgentId?: string | null | undefined;
    filters?: SupportTicketAgentFilters | undefined;
  },
): boolean {
  if (input.assignedAgentId && ticket.assignedAgentId !== input.assignedAgentId) return false;
  if (
    input.visibleToAgentUserId &&
    ticket.assignedAgentId !== input.visibleToAgentUserId &&
    !(ticket.assignedAgentId === null && ticket.status === 'Open')
  ) {
    return false;
  }
  const f = input.filters ?? {};
  if (f.tenantId && ticket.tenantId !== f.tenantId) return false;
  if (f.status && ticket.status !== f.status) return false;
  if (f.priority && ticket.priority !== f.priority) return false;
  return true;
}

interface Actor {
  readonly userId: string;
  readonly tenantId: string;
  readonly actorType: string;
  readonly permissions: readonly string[];
}

async function harness(tickets: readonly SupportTicket[], actor: Actor, opts: { attachmentStatus?: string } = {}) {
  const principal: AuthenticatedPrincipal = {
    ...actor,
    permissionVersion: 1,
    permissions: [],
    sessionId: undefined,
    jti: undefined,
    raw: { session_surface: 'platform_console', app: 'platform_console' },
  };
  const records: Recorded[] = [];
  const snaps = tickets.map((t) => t.toSnapshot());
  const byConversation = new Map(snaps.map((s) => [s.conversationId, s]));
  const fileId = u();
  const supportTickets = {
    findById: async (id: string) => tickets.find((t) => t.id === id) ?? null,
    listForAgentTenant: vi.fn(
      async (input: {
        visibleToAgentUserId?: string | null;
        assignedAgentId?: string | null;
        filters?: SupportTicketAgentFilters;
      }) => snaps.filter((s) => visible(s, input)),
    ),
    countForAgentTenant: vi.fn(
      async (
        _agentTenantId: string,
        assignedAgentId?: string | null,
        _includeClosed?: boolean,
        visibleToAgentUserId?: string | null,
        filters?: SupportTicketAgentFilters,
      ) => snaps.filter((s) => visible(s, { assignedAgentId, visibleToAgentUserId, filters })).length,
    ),
    // Igual que el repositorio: solo tickets vivos, agrupados.
    summarizeForAgentTenant: vi.fn(async (input: { visibleToAgentUserId?: string | null }) =>
      snaps
        .filter((s) => visible(s, input) && s.status !== 'Resolved' && s.status !== 'Closed')
        .map((s) => ({ status: s.status, priority: s.priority, assignedAgentId: s.assignedAgentId, count: 1 })),
    ),
  };
  const cloudStorageDownload = {
    getDownloadUrl: vi.fn(async () => ({
      downloadUrl: 'https://storage.example/signed',
      expiresAtUtc: '2026-12-04T10:05:00.000Z',
    })),
  };
  const cloudStorageUpload = {
    initiate: vi.fn(async () => ({ fileId, uploadUrl: 'https://storage.example/put', expiresAtUtc: 'x' })),
    complete: vi.fn(async () => ({ status: 'Pending' })),
  };
  const container = {
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({
        userId: actor.userId,
        tenantId: actor.tenantId,
        actorType: actor.actorType,
        permissions: [...actor.permissions],
      }),
    ]),
    platform: { getPlatformTenantId: () => PLATFORM },
    supportTickets,
    conversations: {
      // La conversación del ticket: el único participante del lado de soporte es el marcador «Support Team».
      findById: async (tenantId: string, conversationId: string) => {
        const snap = byConversation.get(conversationId);
        if (!snap || snap.tenantId !== tenantId) return null;
        return {
          isParticipant: (userId: string) => userId === PLATFORM || userId === snap.openedByUserId,
          historyVisibleFrom: () => null,
          ensureCanWrite: () => Result.ok(undefined),
        };
      },
    },
    attachmentTracking: {
      findByFileId: async (id: string) => {
        const snap = snaps[0];
        if (id !== fileId || !snap) return null;
        return {
          fileId,
          tenantId: snap.tenantId,
          conversationId: snap.conversationId,
          messageId: u(),
          status: opts.attachmentStatus ?? 'Available',
        };
      },
    },
    attachmentReservations: { reserve: vi.fn(async () => undefined) },
    cloudStorageDownload,
    cloudStorageUpload,
    cloudStorageMetadata: {
      getMetadata: async () => ({ fileName: 'w2.pdf', sizeBytes: 10, contentType: 'application/pdf', status: 'Available' }),
    },
    userDirectory: { findByUserId: async () => null, findByUserIds: async () => [] },
    operatorAudit: {
      record: vi.fn(async (operator: Recorded['operator'], action: Recorded['action']) => {
        records.push({ operator, action });
      }),
    },
  } as unknown as AppContainer;
  const app = Fastify();
  app.decorate('authenticate', async (request: FastifyRequest, _reply: FastifyReply) => {
    request.principal = principal;
  });
  registerHttpErrorHandler(app);
  await registerSupportRoutes(app, container);
  await app.ready();
  const inject = async (method: 'GET' | 'POST', url: string, payload?: object) => {
    const response = await app.inject({ method, url, remoteAddress: '198.51.100.23', ...(payload ? { payload } : {}) });
    await app.close();
    return response;
  };
  return { inject, records, supportTickets, cloudStorageDownload, cloudStorageUpload, fileId };
}

// Todo operador de la consola es PlatformAdmin: lo que puede hacer lo deciden sus permisos.
const consoleAgent = (permissions: readonly string[] = [AGENT]): Actor => ({
  userId: u(),
  tenantId: PLATFORM,
  actorType: 'PlatformAdmin',
  permissions,
});

beforeEach(() => {
  configurePlatformBypass({ current: async () => 'Enforce', recordWouldDeny: () => undefined });
});

afterEach(() => {
  configurePlatformBypass(undefined);
  vi.clearAllMocks();
});

describe('GET /communication/support (console inbox)', () => {
  it('ticket filters by tenant return only that office', async () => {
    const supervisor = consoleAgent([AGENT, SUPERVISE]);
    const office = u();
    const tickets = [ticketOf({ tenantId: office }), ticketOf(), ticketOf({ tenantId: office, status: 'Open', assignedAgentId: null })];
    const { inject, supportTickets } = await harness(tickets, supervisor);

    const response = await inject('GET', `/communication/support?view=agent&tenantId=${office}`);

    expect(response.statusCode).toBe(200);
    const body = response.json<{ items: { tenantId: string }[]; totalCount: number }>();
    expect(body.items).toHaveLength(2);
    expect(body.items.every((item) => item.tenantId === office)).toBe(true);
    expect(body.totalCount).toBe(2);
    expect(supportTickets.listForAgentTenant).toHaveBeenCalledWith(
      expect.objectContaining({ filters: expect.objectContaining({ tenantId: office }) }),
    );
  });

  it('filters by status and priority in the server and rejects unknown values', async () => {
    const supervisor = consoleAgent([AGENT, SUPERVISE]);
    const tickets = [ticketOf({ priority: 'Urgent' }), ticketOf({ priority: 'Low' })];
    const { inject } = await harness(tickets, supervisor);

    const response = await inject('GET', '/communication/support?view=agent&priority=Urgent&status=Claimed');

    expect(response.statusCode).toBe(200);
    expect(response.json<{ items: unknown[] }>().items).toHaveLength(1);

    const bad = await (await harness(tickets, supervisor)).inject('GET', '/communication/support?view=agent&status=Lost');
    expect(bad.statusCode).toBe(400);
  });

  it('a console agent without supervise sees only its tickets and the unassigned queue', async () => {
    const agent = consoleAgent();
    const mine = ticketOf({ assignedAgentId: agent.userId });
    const queue = ticketOf({ assignedAgentId: null, status: 'Open', claimedAtUtc: null });
    const other = ticketOf();
    const { inject, records } = await harness([mine, queue, other], agent);

    const response = await inject('GET', '/communication/support?view=agent');

    expect(response.statusCode).toBe(200);
    const ids = response.json<{ items: { id: string }[] }>().items.map((item) => item.id);
    expect(ids.sort()).toEqual([mine.id, queue.id].sort());
    expect(records).toHaveLength(0);
  });

  it('a supervisor listing every ticket is recorded as a sensitive read', async () => {
    const supervisor = consoleAgent([AGENT, SUPERVISE]);
    const office = u();
    const { inject, records } = await harness([ticketOf({ tenantId: office }), ticketOf()], supervisor);

    const response = await inject('GET', `/communication/support?view=agent&tenantId=${office}&q=upload`);

    expect(response.statusCode).toBe(200);
    expect(records).toHaveLength(1);
    expect(records[0]?.action).toEqual({
      action: 'communication.support_tickets_listed',
      resourceType: 'SupportTicket',
      resourceId: 'inbox',
      targetTenantId: office,
      isSensitiveRead: true,
      after: { items: 1 },
    });
    // El texto buscado nunca viaja al registro.
    expect(JSON.stringify(records)).not.toContain('upload');
  });

  it('an operator without agent nor supervise is turned away from the inbox', async () => {
    const { inject } = await harness([ticketOf()], consoleAgent(['platform.config.read']));

    const response = await inject('GET', '/communication/support?view=agent');

    expect(response.statusCode).toBe(403);
  });
});

describe('GET /communication/support/counts (console overview)', () => {
  it('a supervisor gets open, unassigned, urgent and own ticket counts', async () => {
    const supervisor = consoleAgent([AGENT, SUPERVISE]);
    const tickets = [
      ticketOf({ assignedAgentId: null, status: 'Open', claimedAtUtc: null, priority: 'Urgent' }),
      ticketOf({ assignedAgentId: supervisor.userId, priority: 'Normal' }),
      ticketOf({ status: 'WaitingCustomer', priority: 'Urgent' }),
      ticketOf({ assignedAgentId: supervisor.userId, status: 'Resolved', priority: 'Urgent' }),
      ticketOf({ status: 'Closed' }),
    ];
    const { inject, records } = await harness(tickets, supervisor);

    const response = await inject('GET', '/communication/support/counts');

    expect(response.statusCode).toBe(200);
    expect(response.json()).toEqual({ open: 3, unassigned: 1, urgent: 2, mine: 1 });
    // Solo números: no es lectura sensible.
    expect(records).toHaveLength(0);
  });

  it('a console agent counts only its tickets and the unassigned queue', async () => {
    const agent = consoleAgent();
    const tickets = [
      ticketOf({ assignedAgentId: null, status: 'Open', claimedAtUtc: null, priority: 'Normal' }),
      ticketOf({ assignedAgentId: agent.userId, priority: 'Urgent' }),
      ticketOf({ priority: 'Urgent' }),
    ];
    const { inject, supportTickets } = await harness(tickets, agent);

    const response = await inject('GET', '/communication/support/counts');

    expect(response.statusCode).toBe(200);
    expect(response.json()).toEqual({ open: 2, unassigned: 1, urgent: 1, mine: 1 });
    expect(supportTickets.summarizeForAgentTenant).toHaveBeenCalledWith({
      agentTenantId: PLATFORM,
      visibleToAgentUserId: agent.userId,
    });
  });

  it('an operator without agent nor supervise gets no counts', async () => {
    const { inject } = await harness([ticketOf()], consoleAgent(['platform.config.read']));

    const response = await inject('GET', '/communication/support/counts');

    expect(response.statusCode).toBe(403);
  });

  it('an office user gets no counts', async () => {
    const office: Actor = { userId: u(), tenantId: u(), actorType: 'Employee', permissions: [AGENT] };
    const { inject } = await harness([ticketOf()], office);

    const response = await inject('GET', '/communication/support/counts');

    expect(response.statusCode).toBe(403);
  });
});

describe('GET /communication/support/:id (console detail)', () => {
  it('a console agent cannot open the detail of a ticket assigned to another agent', async () => {
    const ticket = ticketOf();
    const { inject } = await harness([ticket], consoleAgent());

    const response = await inject('GET', `/communication/support/${ticket.id}`);

    expect(response.statusCode).toBe(403);
  });

  it('a supervisor opens any ticket and the read is recorded', async () => {
    const ticket = ticketOf();
    const supervisor = consoleAgent([AGENT, SUPERVISE]);
    const { inject, records } = await harness([ticket], supervisor);

    const response = await inject('GET', `/communication/support/${ticket.id}`);

    expect(response.statusCode).toBe(200);
    expect(records[0]?.action).toEqual({
      action: 'communication.support_ticket_read',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      isSensitiveRead: true,
    });
  });
});

describe('GET /communication/support/:id/messages (console chat)', () => {
  it('an unknown ticket answers 404 Support.NotFound', async () => {
    const { inject } = await harness([ticketOf()], consoleAgent([AGENT, SUPERVISE]));

    const response = await inject('GET', `/communication/support/${u()}/messages`);

    expect(response.statusCode).toBe(404);
    expect(response.json()).toMatchObject({ code: 'Support.NotFound' });
  });
});

describe('support chat attachments for the console', () => {
  it('unassigned agent cannot open another ticket attachment', async () => {
    const ticket = ticketOf();
    const { inject, records, cloudStorageDownload, fileId } = await harness([ticket], consoleAgent());

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/${fileId}/download-url`);

    expect(response.statusCode).toBe(403);
    expect(response.json().code).toBe('Auth.Forbidden');
    expect(cloudStorageDownload.getDownloadUrl).not.toHaveBeenCalled();
    expect(records[0]?.action).toMatchObject({
      action: 'communication.support_attachment_opened',
      outcome: 'Denied',
      isSensitiveRead: true,
    });
  });

  it('the assigned agent gets a short signed url and the read is recorded', async () => {
    const agent = consoleAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    const { inject, records, cloudStorageDownload, fileId } = await harness([ticket], agent);

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/${fileId}/download-url`);

    expect(response.statusCode).toBe(200);
    expect(response.json()).toEqual({
      downloadUrl: 'https://storage.example/signed',
      expiresAtUtc: '2026-12-04T10:05:00.000Z',
    });
    // La URL la firma CloudStorage para la oficina dueña del chat, nunca para la de plataforma.
    expect(cloudStorageDownload.getDownloadUrl).toHaveBeenCalledWith(ticket.tenantId, fileId);
    expect(records[0]?.action).toEqual({
      action: 'communication.support_attachment_opened',
      resourceType: 'SupportTicket',
      resourceId: ticket.id,
      targetTenantId: ticket.tenantId,
      ticketId: ticket.id,
      isSensitiveRead: true,
      after: { fileId },
    });
    expect(JSON.stringify(records)).not.toContain('signed');
  });

  it('a supervisor opens the attachment of any ticket and it is recorded', async () => {
    const ticket = ticketOf();
    const { inject, records, fileId } = await harness([ticket], consoleAgent([AGENT, SUPERVISE]));

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/${fileId}/download-url`);

    expect(response.statusCode).toBe(200);
    expect(records).toHaveLength(1);
  });

  it('the agent reads the metadata of its ticket attachment', async () => {
    const agent = consoleAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    const { inject, records, fileId } = await harness([ticket], agent);

    const response = await inject('GET', `/communication/support/${ticket.id}/attachments/${fileId}`);

    expect(response.statusCode).toBe(200);
    expect(response.json()).toMatchObject({ fileId, status: 'Available' });
    expect(records[0]?.action).toMatchObject({ action: 'communication.support_attachment_viewed', isSensitiveRead: true });
  });

  it('an attachment removed by security checks answers 403 without a url', async () => {
    const agent = consoleAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    const { inject, fileId, cloudStorageDownload } = await harness([ticket], agent, { attachmentStatus: 'Infected' });

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/${fileId}/download-url`);

    expect(response.statusCode).toBe(403);
    expect(cloudStorageDownload.getDownloadUrl).not.toHaveBeenCalled();
  });

  it('the assigned agent starts an upload as Support Team in the office of the ticket', async () => {
    const agent = consoleAgent();
    const ticket = ticketOf({ assignedAgentId: agent.userId });
    const { inject, cloudStorageUpload } = await harness([ticket], agent);

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/upload`, {
      originalName: 'steps.png',
      contentType: 'image/png',
      sizeBytes: 1200,
    });

    expect(response.statusCode).toBe(201);
    expect(cloudStorageUpload.initiate).toHaveBeenCalledWith(
      ticket.tenantId,
      expect.objectContaining({ conversationId: ticket.conversationId, uploadedByUserId: PLATFORM }),
    );
  });

  it('an agent that did not claim the ticket cannot upload to it', async () => {
    const ticket = ticketOf({ assignedAgentId: null, status: 'Open', claimedAtUtc: null });
    const { inject, cloudStorageUpload } = await harness([ticket], consoleAgent());

    const response = await inject('POST', `/communication/support/${ticket.id}/attachments/upload`, {
      originalName: 'steps.png',
      contentType: 'image/png',
      sizeBytes: 1200,
    });

    expect(response.statusCode).toBe(403);
    expect(cloudStorageUpload.initiate).not.toHaveBeenCalled();
  });
});
