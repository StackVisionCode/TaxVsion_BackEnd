import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { SupportTicket, type SupportTicketSnapshot } from '../../src/domain/support/support-ticket.js';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { Result } from '../../src/domain/shared/result.js';
import { openSupportTicket, type OpenSupportTicketDeps } from '../../src/application/use-cases/open-support-ticket.js';
import { createAttachmentUpload } from '../../src/application/use-cases/create-attachment-upload.js';
import { getSupportAttachmentMetadata } from '../../src/application/use-cases/support-attachments.js';
import { publishSupportMessageAdded } from '../../src/application/use-cases/publish-support-message-added.js';
import {
  claimOfficeSupportTicket,
  isOfficeSupportDesk,
  listOfficeSupportTickets,
} from '../../src/application/use-cases/office-support.js';

/**
 * CG-11 (D-96): el cliente del portal elige a quién escribe. "My office" va a la bandeja de soporte de su oficina;
 * "Technical problem with the app" llega a TaxOffix, sin los adjuntos del cliente.
 */
const u = () => randomUUID();
const NOW = new Date('2026-12-11T00:00:00.000Z');

function ticketOf(overrides: Partial<SupportTicketSnapshot> & Record<string, unknown> = {}): SupportTicket {
  const tenantId = (overrides.tenantId as string | undefined) ?? u();
  return SupportTicket.rehydrate({
    id: u(),
    tenantId,
    agentTenantId: tenantId,
    openedByUserId: u(),
    assignedAgentId: null,
    conversationId: u(),
    subject: 'Question about my return',
    category: 'Other',
    priority: 'Normal',
    status: 'Open',
    openedAtUtc: NOW,
    claimedAtUtc: null,
    resolvedAtUtc: null,
    closedAtUtc: null,
    updatedAtUtc: NOW,
    route: 'Office',
    customerId: u(),
    ...overrides,
  } as SupportTicketSnapshot);
}

function openDeps(over: Record<string, unknown> = {}) {
  const enqueue = vi.fn();
  const saved: { ticket?: SupportTicket } = {};
  const deps = {
    conversations: { save: vi.fn() },
    supportTickets: { save: vi.fn(async (t: SupportTicket) => void (saved.ticket = t)) },
    publisher: { enqueue },
    platform: { getPlatformTenantId: () => PLATFORM },
    settings: { get: vi.fn().mockResolvedValue({ chatEnabled: true }) },
    userPermissions: {
      findActiveSupportRecipients: vi.fn(async (_tenant: string, permission: string) =>
        permission === 'customers.view_all' ? [{ userId: ADMIN }] : [{ userId: PLATFORM_AGENT }],
      ),
      findByUserId: vi.fn(async () => null),
    },
    customerPortalAccounts: {
      findActiveByUserId: vi.fn(async () => ({ customerId: CUSTOMER, tenantId: OFFICE, userId: CLIENT, isActive: true })),
    },
    customerAssignments: {
      getAssignedUserIds: vi.fn(async () => [PREPARER]),
      isAssigned: vi.fn(async (_t: string, _c: string, userId: string) => userId === PREPARER),
      getAssignedCustomerIds: vi.fn(async () => [CUSTOMER]),
    },
    emitter: { addUserToConversation: vi.fn() },
    ...over,
  } as unknown as OpenSupportTicketDeps;
  return { deps, enqueue, saved };
}

const PLATFORM = u();
const PLATFORM_AGENT = u();
const OFFICE = u();
const CUSTOMER = u();
const CLIENT = u();
const ADMIN = u();
const PREPARER = u();

const clientOpener = { userId: CLIENT, displayName: 'Carla', actorType: 'CustomerPortal' };

describe('SupportTicket routing', () => {
  it('an office request stays in the office (same tenant on both sides)', () => {
    const r = SupportTicket.open({
      tenantId: OFFICE,
      agentTenantId: OFFICE,
      openedByUserId: CLIENT,
      conversationId: u(),
      subject: 'Question about my return',
      route: 'Office',
      customerId: CUSTOMER,
    } as Parameters<typeof SupportTicket.open>[0]);
    expect(r.isSuccess).toBe(true);
    if (r.isSuccess) expect((r.value.toSnapshot() as { route?: string }).route).toBe('Office');
  });

  it('TaxOffix never reads an office request, not even a supervisor', () => {
    const ticket = ticketOf({ tenantId: OFFICE });
    expect(
      ticket.canBeAccessedBy({ actorUserId: u(), actorTenantId: PLATFORM, actorHasAgentPermission: true, isPlatformAdmin: true }),
    ).toBe(false);
  });

  it('a client cannot attach files to a TaxOffix request; office requests and staff tickets can', () => {
    const toTaxOffix = ticketOf({ tenantId: OFFICE, agentTenantId: PLATFORM, openedByUserId: CLIENT, route: 'Platform' });
    const toOffice = ticketOf({ tenantId: OFFICE, openedByUserId: CLIENT });
    const staffTicket = ticketOf({ tenantId: OFFICE, agentTenantId: PLATFORM, route: 'Platform', customerId: null });
    const t = (ticket: SupportTicket) => (ticket as unknown as { acceptsAttachmentsFrom(id: string): boolean }).acceptsAttachmentsFrom;
    expect(t(toTaxOffix).call(toTaxOffix, CLIENT)).toBe(false);
    expect(t(toTaxOffix).call(toTaxOffix, PLATFORM)).toBe(true);
    expect(t(toOffice).call(toOffice, CLIENT)).toBe(true);
    expect(t(staffTicket).call(staffTicket, staffTicket.openedByUserId)).toBe(true);
  });
});

describe('openSupportTicket routing', () => {
  it('a client request goes to the office by default, to the staff who see that client', async () => {
    const { deps, enqueue, saved } = openDeps();
    const r = await openSupportTicket(
      { tenantId: OFFICE, correlationId: 'c', opener: clientOpener, subject: 'My refund', category: 'Other' },
      deps,
    );
    expect(r.isSuccess).toBe(true);
    const snap = saved.ticket?.toSnapshot() as (SupportTicketSnapshot & { route?: string; customerId?: string }) | undefined;
    expect(snap?.route).toBe('Office');
    expect(snap?.agentTenantId).toBe(OFFICE);
    expect(snap?.customerId).toBe(CUSTOMER);
    const event = enqueue.mock.calls[0]?.[0] as { agentTenantId: string; supportRecipientUserIds: string[] };
    expect(event.agentTenantId).toBe(OFFICE);
    expect([...event.supportRecipientUserIds].sort()).toEqual([ADMIN, PREPARER].sort());
  });

  it('"Technical problem with the app" goes to TaxOffix', async () => {
    const { deps, saved } = openDeps();
    const r = await openSupportTicket(
      {
        tenantId: OFFICE,
        correlationId: 'c',
        opener: clientOpener,
        subject: 'The app crashes',
        category: 'Technical',
        route: 'Platform',
      } as Parameters<typeof openSupportTicket>[0],
      deps,
    );
    expect(r.isSuccess).toBe(true);
    const snap = saved.ticket?.toSnapshot() as (SupportTicketSnapshot & { route?: string; customerId?: string }) | undefined;
    expect(snap?.route).toBe('Platform');
    expect(snap?.agentTenantId).toBe(PLATFORM);
    expect(snap?.customerId).toBe(CUSTOMER);
  });

  it('a client without an active portal account cannot open a TaxOffix request (its files would not be withheld)', async () => {
    const { deps, saved } = openDeps({ customerPortalAccounts: { findActiveByUserId: vi.fn(async () => null) } });
    const r = await openSupportTicket(
      {
        tenantId: OFFICE,
        correlationId: 'c',
        opener: clientOpener,
        subject: 'The app crashes',
        category: 'Technical',
        route: 'Platform',
      } as Parameters<typeof openSupportTicket>[0],
      deps,
    );
    expect(r.isSuccess).toBe(false);
    if (!r.isSuccess) expect(r.error.code).toBe('Support.ClientAccountNotFound');
    expect(saved.ticket).toBeUndefined();
  });

  it('staff cannot route a ticket to their own office', async () => {
    const { deps } = openDeps();
    const r = await openSupportTicket(
      {
        tenantId: OFFICE,
        correlationId: 'c',
        opener: { userId: ADMIN, displayName: 'Ana', actorType: 'TenantAdmin' },
        subject: 'Push notifications',
        category: 'Technical',
        route: 'Office',
      } as Parameters<typeof openSupportTicket>[0],
      deps,
    );
    expect(r.isSuccess).toBe(false);
    if (!r.isSuccess) expect(r.error.code).toBe('Support.OfficeRouteForClientsOnly');
  });
});

describe('client attachments never reach TaxOffix', () => {
  it('the client cannot start an upload in a TaxOffix request', async () => {
    const ticket = ticketOf({ tenantId: OFFICE, agentTenantId: PLATFORM, openedByUserId: CLIENT, route: 'Platform' });
    const initiate = vi.fn();
    const conversation = {
      isParticipant: () => true,
      ensureCanWrite: () => Result.okVoid(),
      supportTicketId: ticket.id,
    } as unknown as Conversation;
    const r = await createAttachmentUpload(
      { tenantId: OFFICE, userId: CLIENT, conversationId: ticket.conversationId, originalName: 'w2.pdf', contentType: 'application/pdf', sizeBytes: 10 },
      {
        conversations: { findById: async () => conversation },
        cloudStorageUpload: { initiate, complete: vi.fn() },
        attachmentReservations: { reserve: vi.fn(), consume: vi.fn(), purgeOlderThan: vi.fn() },
        supportTickets: { findById: async () => ticket, findByConversationId: async () => ticket },
      } as unknown as Parameters<typeof createAttachmentUpload>[1],
    );
    expect(r.isSuccess).toBe(false);
    if (!r.isSuccess) expect(r.error.code).toBe('Support.AttachmentsNotAllowed');
    expect(initiate).not.toHaveBeenCalled();
  });

  it('a TaxOffix agent cannot open a file in a request opened by a client', async () => {
    const agent = u();
    const ticket = ticketOf({
      tenantId: OFFICE,
      agentTenantId: PLATFORM,
      openedByUserId: CLIENT,
      route: 'Platform',
      assignedAgentId: agent,
      status: 'Claimed',
    });
    const r = await getSupportAttachmentMetadata(
      {
        ticketId: ticket.id,
        fileId: u(),
        actor: { userId: agent, tenantId: PLATFORM, hasAgentPermission: true, canSupervise: false, isPlatformSide: true },
      },
      { supportTickets: { findById: async () => ticket } } as unknown as Parameters<typeof getSupportAttachmentMetadata>[1],
    );
    expect(r.isSuccess).toBe(false);
    if (!r.isSuccess) expect(r.error.code).toBe('Support.ClientAttachmentsWithheld');
  });
});

describe('office support desk', () => {
  const access = {
    userPermissions: {
      findByUserId: vi.fn(async (id: string) => (id === ADMIN ? { permissions: ['customers.view_all'] } : { permissions: [] })),
      findActiveSupportRecipients: vi.fn(async () => [{ userId: ADMIN }]),
    },
    customerAssignments: {
      isAssigned: vi.fn(async (_t: string, _c: string, userId: string) => userId === PREPARER),
      getAssignedCustomerIds: vi.fn(async (_t: string, userId: string) => (userId === PREPARER ? [CUSTOMER] : [])),
      getAssignedUserIds: vi.fn(async () => [PREPARER]),
    },
  };

  it('admins and the client\'s assigned staff handle the request; other staff do not', async () => {
    const ticket = ticketOf({ tenantId: OFFICE, customerId: CUSTOMER });
    const staff = (userId: string, actorType = 'TenantEmployee') => ({ userId, tenantId: OFFICE, actorType });
    expect(await isOfficeSupportDesk(ticket, staff(ADMIN, 'TenantAdmin'), access as never)).toBe(true);
    expect(await isOfficeSupportDesk(ticket, staff(PREPARER), access as never)).toBe(true);
    expect(await isOfficeSupportDesk(ticket, staff(u()), access as never)).toBe(false);
    expect(await isOfficeSupportDesk(ticket, { userId: PREPARER, tenantId: u(), actorType: 'TenantEmployee' }, access as never)).toBe(false);
  });

  it('the office inbox of a preparer only lists the requests of their clients', async () => {
    const listForAgentTenant = vi.fn(async () => []);
    const r = await listOfficeSupportTickets(
      { tenantId: OFFICE, staff: { userId: PREPARER, tenantId: OFFICE, actorType: 'TenantEmployee' }, page: 1, size: 20 },
      {
        ...access,
        supportTickets: { listForAgentTenant, countForAgentTenant: vi.fn(async () => 0) },
        userDirectory: { findByUserId: vi.fn(async () => null) },
      } as never,
    );
    expect(r.isSuccess).toBe(true);
    expect(listForAgentTenant).toHaveBeenCalledWith(
      expect.objectContaining({ agentTenantId: OFFICE, filters: expect.objectContaining({ route: 'Office', customerIds: [CUSTOMER] }) }),
    );
  });

  it('taking a request adds the staff member to its chat and assigns it', async () => {
    const ticket = ticketOf({ tenantId: OFFICE, customerId: CUSTOMER });
    const conversationResult = Conversation.startSupport({
      tenantId: OFFICE,
      ticketId: ticket.id,
      agent: { userId: OFFICE, displayName: 'Office team', actorType: 'TenantAdmin' },
      customer: clientOpener,
    });
    if (!conversationResult.isSuccess) throw new Error('conversation');
    const conversation = conversationResult.value;
    const enqueue = vi.fn();
    const addUserToConversation = vi.fn();
    const r = await claimOfficeSupportTicket(
      {
        ticketId: ticket.id,
        correlationId: 'c',
        staff: { userId: PREPARER, tenantId: OFFICE, actorType: 'TenantEmployee', displayName: 'Pedro' },
      },
      {
        ...access,
        supportTickets: { findById: async () => ticket, save: vi.fn() },
        conversations: { findById: async () => conversation, save: vi.fn() },
        publisher: { enqueue },
        emitter: { addUserToConversation },
      } as never,
    );
    expect(r.isSuccess).toBe(true);
    expect(ticket.assignedAgentId).toBe(PREPARER);
    expect(conversation.isParticipant(PREPARER)).toBe(true);
    expect(addUserToConversation).toHaveBeenCalledWith({ tenantId: OFFICE, userId: PREPARER, conversationId: ticket.conversationId });
    expect(enqueue).toHaveBeenCalledWith(expect.objectContaining({ eventType: 'communication.support.claimed.v1' }));
  });

  it('a staff member who does not see the client cannot take the request', async () => {
    const ticket = ticketOf({ tenantId: OFFICE, customerId: CUSTOMER });
    const r = await claimOfficeSupportTicket(
      { ticketId: ticket.id, correlationId: 'c', staff: { userId: u(), tenantId: OFFICE, actorType: 'TenantEmployee', displayName: 'X' } },
      { ...access, supportTickets: { findById: async () => ticket, save: vi.fn() } } as never,
    );
    expect(r.isSuccess).toBe(false);
    if (!r.isSuccess) expect(r.error.code).toBe('Auth.Forbidden');
  });

  it('a staff reply in an office request is the office answering, not the client', async () => {
    const ticket = ticketOf({ tenantId: OFFICE, openedByUserId: CLIENT, assignedAgentId: PREPARER, status: 'Claimed' });
    const enqueue = vi.fn();
    await publishSupportMessageAdded(
      {
        tenantId: OFFICE,
        correlationId: 'c',
        ticketId: ticket.id,
        conversationId: ticket.conversationId,
        messageId: u(),
        senderUserId: PREPARER,
        sentAtUtc: NOW.toISOString(),
      },
      { publisher: { enqueue }, supportTickets: { findById: async () => ticket, findByConversationId: async () => ticket } } as never,
    );
    expect(enqueue).toHaveBeenCalledWith(expect.objectContaining({ senderRole: 'Agent' }));
  });
});
