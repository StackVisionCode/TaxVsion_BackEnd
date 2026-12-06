import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { FakeEffectiveSettingsResolver } from '../helpers/fake-effective-settings.js';
import type { SfuService } from '../../src/application/ports/sfu-service.js';
import type { PresenceService } from '../../src/application/ports/presence-service.js';
import type { RecordingSessionRepository } from '../../src/application/ports/recording-repository.js';
import type { IdempotencyStore } from '../../src/application/ports/idempotency-store.js';
import { Meeting } from '../../src/domain/meetings/meeting.js';
import type { MeetingRepository } from '../../src/application/ports/meeting-repository.js';
import type { MeetingInvitation } from '../../src/domain/meetings/meeting-invitation.js';
import type { MeetingSnapshot } from '../../src/domain/meetings/meeting.js';
import type { IntegrationEventPublisher } from '../../src/application/ports/integration-event-publisher.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import type { PasscodeHasher } from '../../src/application/ports/passcode-hasher.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import type { TurnCredentialFactory } from '../../src/application/ports/turn-credential-factory.js';
import type {
  CustomerPortalAccountRepository,
  CustomerPortalAccountSnapshot,
} from '../../src/application/ports/customer-portal-account-repository.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import type { TenantHostResolver } from '../../src/application/ports/tenant-host-resolver.js';
import type { SocketEnvelope } from '../../src/contracts/socket/socket-envelope.js';
import { startMeeting, endMeeting } from '../../src/application/use-cases/meeting-lifecycle.js';
import { createMeetingInvitations } from '../../src/application/use-cases/create-meeting-invitations.js';
import { resolveInvitationToken } from '../../src/application/use-cases/resolve-invitation-token.js';
import { revokeMeetingInvitation } from '../../src/application/use-cases/revoke-meeting-invitation.js';
import { listMeetingInvitations } from '../../src/application/use-cases/list-meeting-invitations.js';
import { joinMeeting } from '../../src/application/use-cases/join-meeting.js';
import { defined } from '../helpers/defined.js';

function u(): string {
  return randomUUID();
}

/** F6 (D-47): External va a `/meet/{token}` (CRM); Customer sigue con `?token=` (portal). */
function tokenFromJoinUrl(joinUrl: string): string {
  const url = new URL(joinUrl);
  const guest = url.pathname.match(/\/meet\/([^/]+)$/);
  return guest ? decodeURIComponent(defined(guest[1])) : defined(url.searchParams.get('token'));
}

class FakeMeetingRepository implements MeetingRepository {
  async listActiveHostedBy(): Promise<Meeting[]> {
    return [];
  }
  async countActiveHostedBy(): Promise<number> {
    return 0;
  }
  async listScheduledWithParticipant(): Promise<Meeting[]> {
    return [];
  }
  async countScheduledWithParticipant(): Promise<number> {
    return 0;
  }
  async listOpenInvitationsForInvitee(): Promise<MeetingInvitation[]> {
    return [];
  }
  private readonly meetings = new Map<string, Meeting>();
  private readonly invitations = new Map<string, MeetingInvitation>();

  async save(meeting: Meeting): Promise<void> {
    this.meetings.set(meeting.id, meeting);
  }
  async findById(tenantId: string, meetingId: string): Promise<Meeting | null> {
    const m = this.meetings.get(meetingId);
    return m && m.tenantId === tenantId ? m : null;
  }
  async findByShortCode(tenantId: string, shortCode: string): Promise<Meeting | null> {
    for (const m of this.meetings.values()) {
      if (m.tenantId === tenantId && m.toSnapshot().shortCode === shortCode) return m;
    }
    return null;
  }
  async findByAppointmentId(): Promise<null> {
    return null;
  }
  async findByShortCodeAnyTenant(): Promise<Meeting | null> {
    return null;
  }
  async findByIdAnyTenant(): Promise<null> {
    return null;
  }
  async saveInvitation(invitation: MeetingInvitation): Promise<void> {
    this.invitations.set(invitation.toSnapshot().id, invitation);
  }
  async findInvitationByHash(tokenHash: string): Promise<MeetingInvitation | null> {
    for (const inv of this.invitations.values()) {
      if (inv.toSnapshot().tokenHash === tokenHash) return inv;
    }
    return null;
  }
  async findInvitationById(tenantId: string, invitationId: string): Promise<MeetingInvitation | null> {
    const inv = this.invitations.get(invitationId);
    return inv && inv.toSnapshot().tenantId === tenantId ? inv : null;
  }
  async listInvitationsByMeeting(tenantId: string, meetingId: string): Promise<MeetingInvitation[]> {
    return [...this.invitations.values()].filter((inv) => {
      const s = inv.toSnapshot();
      return s.tenantId === tenantId && s.meetingId === meetingId;
    });
  }
  async listLive(): Promise<Meeting[]> {
    return [];
  }
  async listScheduledForReminder(): Promise<Meeting[]> {
    return [];
  }
  async listScheduledBefore(): Promise<Meeting[]> {
    return [];
  }
  async listUpcomingForUser(): Promise<MeetingSnapshot[]> {
    return [];
  }
  async countUpcomingForUser(): Promise<number> {
    return 0;
  }
  async listPastForUser(): Promise<MeetingSnapshot[]> {
    return [];
  }
  async countPastForUser(): Promise<number> {
    return 0;
  }
  async getStatsForUser(): Promise<{ today: number; thisWeek: number; liveNow: number; transcriptsAvailable: number }> {
    return { today: 0, thisWeek: 0, liveNow: 0, transcriptsAvailable: 0 };
  }
}

class FakePublisher implements IntegrationEventPublisher {
  readonly events: IntegrationEvent[] = [];
  async enqueue(event: IntegrationEvent): Promise<void> {
    this.events.push(event);
  }
}

class FakePasscodeHasher implements PasscodeHasher {
  async hash(plain: string): Promise<string> {
    return `hashed:${plain}`;
  }
  async verify(hash: string, plain: string): Promise<boolean> {
    return hash === `hashed:${plain}`;
  }
}

class FakeConversationRepository implements ConversationRepository {
  async save(): Promise<void> {}
  async findById(): Promise<null> {
    return null;
  }
  async findByUniquenessKey(): Promise<null> {
    return null;
  }
  async listForUser(): Promise<[]> {
    return [];
  }
  async countUnreadByKind(): Promise<{ Direct: number; Group: number; Support: number; Meeting: number }> {
    return { Direct: 0, Group: 0, Support: 0, Meeting: 0 };
  }
  async countForUser(): Promise<number> {
    return 0;
  }
  async listMessages(): Promise<[]> {
    return [];
  }
  async countUnreadForUser(): Promise<number> {
    return 0;
  }
}

class FakeTurnCredentialFactory implements TurnCredentialFactory {
  issue(): { iceServers: readonly []; expiresAtUtc: string } {
    return { iceServers: [], expiresAtUtc: new Date(0).toISOString() };
  }
}

/** Proyeccion de cuentas de portal: solo `findActiveByCustomerId` importa acá (resolucion customer→userId). */
class FakeCustomerPortalAccounts implements CustomerPortalAccountRepository {
  private readonly byCustomerId = new Map<string, CustomerPortalAccountSnapshot>();
  link(customerId: string, tenantId: string, userId: string): void {
    this.byCustomerId.set(customerId, { customerId, tenantId, userId, isActive: true });
  }
  async upsert(): Promise<void> {}
  async markInactiveByUserId(): Promise<void> {}
  async markActiveByUserId(): Promise<void> {}
  async findActiveByCustomerId(customerId: string): Promise<CustomerPortalAccountSnapshot | null> {
    return this.byCustomerId.get(customerId) ?? null;
  }
  async findActiveByCustomerIds(customerIds: readonly string[]): Promise<CustomerPortalAccountSnapshot[]> {
    return customerIds.map((id) => this.byCustomerId.get(id)).filter((s): s is CustomerPortalAccountSnapshot => !!s);
  }
  async findActiveByUserId(): Promise<CustomerPortalAccountSnapshot | null> {
    return null;
  }
}

/** Captura los emits dirigidos a un usuario (`t:{tenant}:u:{userId}`) para verificar los avisos de lista. */
class FakeEmitter implements RealtimeEmitter {
  readonly toUser: Array<{ userId: string; event: string; payload: unknown }> = [];
  emitToConversation(): void {}
  emitToCall(): void {}
  emitToMeeting(): void {}
  emitToUser<T>(input: { userId: string; event: string; envelope: SocketEnvelope<T> }): void {
    this.toUser.push({ userId: input.userId, event: input.event, payload: input.envelope.payload });
  }
  emitToTenant(): void {}
  emitToTenantStaff(): void {}
  emitToTenantMembers(): void {}
  emitBroadcast(): void {}
}

/** Resolver de host configurable: por defecto null (fuerza el fallback), o un host fijo. */
class FakeTenantHostResolver implements TenantHostResolver {
  constructor(private host: string | null = null) {}
  setHost(host: string | null): void {
    this.host = host;
  }
  async resolveHost(): Promise<string | null> {
    return this.host;
  }
}

function buildHarness() {
  const meetings = new FakeMeetingRepository();
  const publisher = new FakePublisher();
  const passcodes = new FakePasscodeHasher();
  const conversations = new FakeConversationRepository();
  const turn = new FakeTurnCredentialFactory();
  const customerPortalAccounts = new FakeCustomerPortalAccounts();
  const emitter = new FakeEmitter();
  const tenantHostResolver = new FakeTenantHostResolver('manfer.taxproffice.com');
  const effectiveSettings = new FakeEffectiveSettingsResolver();
  // El fin de reunión pasa por el cierre ordenado: SFU, presencia y grabación como dobles mínimos.
  const sfu = { closeMeeting: async () => undefined, closeParticipant: async () => undefined, listProducersForUser: () => [] } as unknown as SfuService;
  const presence = { clearBusy: async () => undefined, markBusy: async () => undefined } as unknown as PresenceService;
  const recordingSessions = { findLatestByScope: async () => null } as unknown as RecordingSessionRepository;
  const idempotency = {} as IdempotencyStore;
  return {
    meetings,
    publisher,
    passcodes,
    conversations,
    turn,
    customerPortalAccounts,
    emitter,
    tenantHostResolver,
    effectiveSettings,
    sfu,
    presence,
    recordingSessions,
    idempotency,
    maxInvitationsPerMeeting: 3,
  };
}

function liveMeeting() {
  const host = { userId: u(), displayName: 'Host' };
  const scheduled = Meeting.schedule({ tenantId: u(), title: 'Consulta', host });
  if (!scheduled.isSuccess) throw new Error();
  const meeting = scheduled.value;
  meeting.start({ hostUserId: host.userId });
  return { meeting, host };
}

describe('createMeetingInvitations', () => {
  it('host creates an invitation for an external invitee and publishes the event', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);

    const result = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'External', email: 'cliente@example.com', name: 'Cliente Externo' }],
      },
      harness,
    );
    expect(result.isSuccess).toBe(true);
    if (!result.isSuccess) return;
    expect(result.value.invitations).toHaveLength(1);
    // Link al SUBDOMINIO del tenant (no app./client.taxproffice.com) → portal del cliente para External.
    // F6 (D-47): el externo entra por la pagina publica de guest del CRM, en la raiz del subdominio.
    expect(result.value.invitations[0]?.joinUrl).toContain('https://manfer.taxproffice.com/meet/');
    expect(harness.publisher.events).toHaveLength(1);
    expect(harness.publisher.events[0]?.eventType).toBe('communication.meeting.invitation_created.v1');
  });

  it('F11 (E-259): no pasa del tope de invitaciones por reunión', async () => {
    const harness = buildHarness(); // tope 3 en el arnés
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const invite = (emails: string[]) =>
      createMeetingInvitations(
        { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId, invitees: emails.map((email) => ({ kind: 'External' as const, email })) },
        harness,
      );
    expect((await invite(['a@x.com', 'b@x.com'])).isSuccess).toBe(true);
    const over = await invite(['c@x.com', 'd@x.com']);
    expect(over.isSuccess ? 'ok' : over.error.code).toBe('Meeting.Invitation.LimitReached');
    expect((await harness.meetings.listInvitationsByMeeting(meeting.tenantId, meeting.id)).length).toBe(2);
  });

  it('F11 (E-259): sin invitados externos permitidos no se crea su enlace', async () => {
    const harness = { ...buildHarness(), effectiveSettings: new FakeEffectiveSettingsResolver({ guestsAllowed: false }) };
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const result = await createMeetingInvitations(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId, invitees: [{ kind: 'External', email: 'x@x.com' }] },
      harness,
    );
    expect(result.isSuccess ? 'ok' : result.error.code).toBe('Meeting.GuestsNotAllowed');
    expect(harness.publisher.events).toHaveLength(0);
  });

  it('rejects when actor is not host/cohost', async () => {
    const harness = buildHarness();
    const { meeting } = liveMeeting();
    await harness.meetings.save(meeting);

    const result = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: u(),
        invitees: [{ kind: 'External', email: 'cliente@example.com' }],
      },
      harness,
    );
    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Meeting.HostOnly');
  });

  it('an employee invitee stores InviteeUserId and pushes meeting.invited to that user room', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const employeeId = u();

    const result = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'Employee', userId: employeeId, email: 'empleado@example.com', name: 'Empleado' }],
      },
      harness,
    );
    expect(result.isSuccess).toBe(true);

    // Se resuelve/guarda el userId destino → la lista (query por userId) mostrará el meeting.
    const invitations = await harness.meetings.listInvitationsByMeeting(meeting.tenantId, meeting.id);
    expect(invitations[0]?.toSnapshot().inviteeUserId).toBe(employeeId);
    // Y el aviso realtime va al room del invitado.
    const invited = harness.emitter.toUser.filter((e) => e.event === 'meeting.invited');
    expect(invited).toHaveLength(1);
    expect(invited[0]?.userId).toBe(employeeId);
    expect(invited[0]?.payload).toMatchObject({ meetingId: meeting.id, status: 'Live', invitedByUserId: host.userId });
  });

  it('a customer invitee is resolved (customerId → portal userId) and notified', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const customerId = u();
    const portalUserId = u();
    harness.customerPortalAccounts.link(customerId, meeting.tenantId, portalUserId);

    const result = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'Customer', customerId, email: 'cliente@example.com', name: 'Cliente' }],
      },
      harness,
    );
    expect(result.isSuccess).toBe(true);

    const invitations = await harness.meetings.listInvitationsByMeeting(meeting.tenantId, meeting.id);
    expect(invitations[0]?.toSnapshot().inviteeUserId).toBe(portalUserId);
    const invited = harness.emitter.toUser.filter((e) => e.event === 'meeting.invited');
    expect(invited).toHaveLength(1);
    expect(invited[0]?.userId).toBe(portalUserId);
  });

  it('an employee and a client sharing a mailbox each get their own invitation; an external with it does not', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const andres = u();
    const customerId = u();
    const portalUserId = u();
    harness.customerPortalAccounts.link(customerId, meeting.tenantId, portalUserId);
    const shared = 'shared@example.com';

    const result = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [
          { kind: 'Employee', userId: andres, email: shared, name: 'Andres' },
          { kind: 'Customer', customerId, email: shared, name: 'Minato' },
          { kind: 'External', email: 'SHARED@example.com', name: 'Same mailbox' },
        ],
      },
      harness,
    );

    expect(result.isSuccess).toBe(true);
    if (!result.isSuccess) return;
    const invitations = (await harness.meetings.listInvitationsByMeeting(meeting.tenantId, meeting.id)).map((i) => i.toSnapshot());
    expect(invitations.map((i) => i.inviteeUserId).sort()).toEqual([andres, portalUserId].sort());
    expect(result.value.skipped.map((s) => s.reason)).toEqual(['AlreadyInvited']);
  });

  it('an external invitee (no account) is not pushed a realtime notice', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);

    await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'External', email: 'externo@example.com', name: 'Externo' }],
      },
      harness,
    );
    expect(harness.emitter.toUser.filter((e) => e.event === 'meeting.invited')).toHaveLength(0);
  });
});

describe('MNT-01: invitation validation inside the meeting office', () => {
  const staff = (tenantId: string, email: string) => ({
    userId: u(), tenantId, displayName: 'Laura Staff', email, isActive: true, actorType: 'TenantEmployee', avatarFileId: null, updatedAtUtc: new Date(),
  });
  const customer = (tenantId: string, email: string) => ({
    customerId: u(), tenantId, displayName: 'Carlos Client', email, isActive: true, avatarFileId: null, updatedAtUtc: new Date(),
  });
  /** Directorios por oficina: cada oficina tiene sus propias filas (el mismo cliente en dos oficinas = dos filas). */
  function directories(rows: { staff?: ReturnType<typeof staff>[]; customers?: ReturnType<typeof customer>[] }) {
    return {
      userDirectory: {
        findByUserId: async () => null,
        findActiveStaffByEmail: async (tenantId: string, email: string) =>
          (rows.staff ?? []).find((r) => r.tenantId === tenantId && r.email.toLowerCase() === email.toLowerCase()) ?? null,
      },
      customerDirectory: {
        findActiveByEmail: async (tenantId: string, email: string) =>
          (rows.customers ?? []).filter((r) => r.tenantId === tenantId && r.email.toLowerCase() === email.toLowerCase()),
      },
    };
  }
  const invite = (harness: ReturnType<typeof buildHarness>, meeting: Meeting, host: { userId: string }, invitees: { email: string }[]) =>
    createMeetingInvitations(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, actorUserId: host.userId, invitees: invitees.map((i) => ({ kind: 'External' as const, ...i })) },
      harness,
    );

  it('an "external" email of a client of THIS office is invited as that client', async () => {
    const { meeting, host } = liveMeeting();
    const client = customer(meeting.tenantId, 'carlos@example.com');
    const harness = { ...buildHarness(), ...directories({ customers: [client] }) };
    await harness.meetings.save(meeting);

    const result = await invite(harness, meeting, host, [{ email: 'Carlos@Example.com' }]);

    expect(result.isSuccess).toBe(true);
    if (!result.isSuccess) return;
    expect(result.value.invitations[0]?.inviteeKind).toBe('Customer');
  });

  it('the same client in another office does not count: it stays external here', async () => {
    const { meeting, host } = liveMeeting();
    const otherOffice = customer(u(), 'carlos@example.com');
    const harness = { ...buildHarness(), ...directories({ customers: [otherOffice] }) };
    await harness.meetings.save(meeting);

    const result = await invite(harness, meeting, host, [{ email: 'carlos@example.com' }]);

    expect(result.isSuccess && result.value.invitations[0]?.inviteeKind).toBe('External');
  });

  it('staff wins when the same email is also a client portal account in the office', async () => {
    const { meeting, host } = liveMeeting();
    const harness = {
      ...buildHarness(),
      ...directories({ staff: [staff(meeting.tenantId, 'laura@example.com')], customers: [customer(meeting.tenantId, 'laura@example.com')] }),
    };
    await harness.meetings.save(meeting);

    const result = await invite(harness, meeting, host, [{ email: 'laura@example.com' }]);

    expect(result.isSuccess && result.value.invitations[0]?.inviteeKind).toBe('Employee');
  });

  it('two clients of the office sharing the email stay external (no guessing)', async () => {
    const { meeting, host } = liveMeeting();
    const harness = {
      ...buildHarness(),
      ...directories({ customers: [customer(meeting.tenantId, 'family@example.com'), customer(meeting.tenantId, 'family@example.com')] }),
    };
    await harness.meetings.save(meeting);

    const result = await invite(harness, meeting, host, [{ email: 'family@example.com' }]);

    expect(result.isSuccess && result.value.invitations[0]?.inviteeKind).toBe('External');
  });

  it('someone already invited (open invitation) or repeated in the batch is skipped and reported', async () => {
    const { meeting, host } = liveMeeting();
    const harness = buildHarness();
    await harness.meetings.save(meeting);
    await invite(harness, meeting, host, [{ email: 'pepe@example.com' }]);

    const again = await invite(harness, meeting, host, [{ email: 'PEPE@example.com' }, { email: 'ana@example.com' }, { email: 'ana@example.com' }]);

    expect(again.isSuccess).toBe(true);
    if (!again.isSuccess) return;
    expect(again.value.invitations.map((i) => i.inviteeEmail)).toEqual(['ana@example.com']);
    expect(again.value.skipped.map((s) => s.email?.toLowerCase())).toEqual(['pepe@example.com', 'ana@example.com']);
  });
});

describe('startMeeting realtime notices', () => {
  it('pushes meeting.started to invited users but not to the host', async () => {
    const harness = buildHarness();
    const host = { userId: u(), displayName: 'Host' };
    const scheduled = Meeting.schedule({ tenantId: u(), title: 'Consulta', host });
    if (!scheduled.isSuccess) throw new Error();
    const meeting = scheduled.value;
    await harness.meetings.save(meeting);

    const employeeId = u();
    await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'Employee', userId: employeeId, name: 'Empleado' }],
      },
      harness,
    );
    harness.emitter.toUser.length = 0; // descartar el `meeting.invited` previo

    const result = await startMeeting(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, hostUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(true);

    const started = harness.emitter.toUser.filter((e) => e.event === 'meeting.started');
    expect(started.map((e) => e.userId)).toEqual([employeeId]);
    expect(started.some((e) => e.userId === host.userId)).toBe(false);
  });

  it('pushes meeting.ended to invited users so their list moves it to past', async () => {
    const harness = buildHarness();
    const host = { userId: u(), displayName: 'Host' };
    const scheduled = Meeting.schedule({ tenantId: u(), title: 'Consulta', host });
    if (!scheduled.isSuccess) throw new Error();
    const meeting = scheduled.value;
    meeting.start({ hostUserId: host.userId });
    await harness.meetings.save(meeting);

    const employeeId = u();
    await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: host.userId,
        invitees: [{ kind: 'Employee', userId: employeeId, name: 'Empleado' }],
      },
      harness,
    );
    harness.emitter.toUser.length = 0; // descartar el `meeting.invited`

    const result = await endMeeting(
      { tenantId: meeting.tenantId, correlationId: u(), meetingId: meeting.id, byUserId: host.userId },
      harness,
    );
    expect(result.isSuccess).toBe(true);

    const ended = harness.emitter.toUser.filter((e) => e.event === 'meeting.ended');
    expect(ended.some((e) => e.userId === employeeId)).toBe(true);
    expect(ended.every((e) => (e.payload as { meetingId: string }).meetingId === meeting.id)).toBe(true);
  });
});

describe('resolveInvitationToken + guest join-meeting flow', () => {
  async function issueInvitation(harness: ReturnType<typeof buildHarness>, meeting: Meeting, hostUserId: string) {
    const created = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: hostUserId,
        invitees: [{ kind: 'External', email: 'guest@example.com', name: 'Invitado Externo' }],
      },
      harness,
    );
    if (!created.isSuccess) throw new Error();
    const joinUrl = defined(created.value.invitations[0]).joinUrl;
    return tokenFromJoinUrl(joinUrl);
  }

  it('resolves a valid token to a short-lived join ticket and lets the guest join the waiting room', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const token = await issueInvitation(harness, meeting, host.userId);

    const resolved = await resolveInvitationToken({ token }, harness);
    expect(resolved.isSuccess).toBe(true);
    if (!resolved.isSuccess) return;
    expect(resolved.value.meetingId).toBe(meeting.id);
    expect(resolved.value.tenantId).toBe(meeting.tenantId);
    expect(typeof resolved.value.shortLivedJoinTicket).toBe('string');

    // Resolviendo NO consume la invitation todavia (solo el join real la consume).
    const invitations = await listMeetingInvitations(
      { tenantId: meeting.tenantId, meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    expect(invitations.isSuccess).toBe(true);
    if (invitations.isSuccess) expect(invitations.value.invitations[0]?.usedAt).toBeNull();

    const guestUserId = defined(resolved.value.invitationId);
    const joinResult = await joinMeeting(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: guestUserId, displayName: 'Invitado Externo', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );
    expect(joinResult.isSuccess).toBe(true);
    if (!joinResult.isSuccess) return;
    expect(joinResult.value.requiresAdmission).toBe(true);
    const guestParticipant = joinResult.value.snapshot.participants.find((p) => p.userId === guestUserId);
    expect(guestParticipant?.status).toBe('Waiting');
    expect(guestParticipant?.role).toBe('Attendee');

    // La invitation queda consumida tras el join real.
    const afterJoin = await listMeetingInvitations(
      { tenantId: meeting.tenantId, meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    if (afterJoin.isSuccess) expect(afterJoin.value.invitations[0]?.usedAt).not.toBeNull();
  });

  it('the same guest re-joins with its link while inside or after Leave (D-48 + F11), but not once the host removed it', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const token = await issueInvitation(harness, meeting, host.userId);
    const resolved = await resolveInvitationToken({ token }, harness);
    if (!resolved.isSuccess) throw new Error();

    const guestUserId = defined(resolved.value.invitationId);
    const first = await joinMeeting(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: guestUserId, displayName: 'Invitado', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );
    expect(first.isSuccess).toBe(true);

    const second = await joinMeeting(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: guestUserId, displayName: 'Invitado', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );
    // Sigue en la sala de espera: es un re-join (recarga), no un segundo uso.
    expect(second.isSuccess).toBe(true);

    const saved = await harness.meetings.findById(meeting.tenantId, meeting.id);
    defined(saved).admit({ hostUserId: host.userId, targetUserId: guestUserId });
    defined(saved).leave({ userId: guestUserId });
    await harness.meetings.save(defined(saved));
    const third = await joinMeeting(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: guestUserId, displayName: 'Invitado', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );
    // F11: salió con Leave y vuelve con su mismo enlace (botón "Rejoin" o recarga).
    expect(third.isSuccess).toBe(true);

    const again = await harness.meetings.findById(meeting.tenantId, meeting.id);
    defined(again).admit({ hostUserId: host.userId, targetUserId: guestUserId });
    defined(again).removeParticipant({ hostUserId: host.userId, targetUserId: guestUserId });
    await harness.meetings.save(defined(again));
    const fourth = await joinMeeting(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: guestUserId, displayName: 'Invitado', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );
    expect(fourth.isSuccess).toBe(false);
    if (!fourth.isSuccess) expect(fourth.error.code).toBe('Meeting.Invitation.AlreadyUsed');
    const relink = await resolveInvitationToken({ token }, harness);
    expect(relink.isSuccess).toBe(false);
  });

  it('a revoked invitation is rejected with the same generic error as not-found (anti-enumeration)', async () => {
    const harness = buildHarness();
    const { meeting, host } = liveMeeting();
    await harness.meetings.save(meeting);
    const token = await issueInvitation(harness, meeting, host.userId);

    const listResult = await listMeetingInvitations(
      { tenantId: meeting.tenantId, meetingId: meeting.id, actorUserId: host.userId },
      harness,
    );
    if (!listResult.isSuccess) throw new Error();
    const invitationId = defined(listResult.value.invitations[0]).id;

    const revokeResult = await revokeMeetingInvitation(
      { tenantId: meeting.tenantId, meetingId: meeting.id, invitationId, actorUserId: host.userId },
      harness,
    );
    expect(revokeResult.isSuccess).toBe(true);

    const resolved = await resolveInvitationToken({ token }, harness);
    expect(resolved.isSuccess).toBe(false);
    if (!resolved.isSuccess) expect(resolved.error.code).toBe('Meeting.Invitation.NotFound');
  });

  it('an unknown token resolves to the same generic not-found error', async () => {
    const harness = buildHarness();
    const resolved = await resolveInvitationToken({ token: 'a'.repeat(64) }, harness);
    expect(resolved.isSuccess).toBe(false);
    if (!resolved.isSuccess) expect(resolved.error.code).toBe('Meeting.Invitation.NotFound');
  });
});

describe('joinMeeting — la invitacion solo sirve para su meeting y su invitado', () => {
  function liveMeetingIn(tenantId: string) {
    const host = { userId: u(), displayName: 'Host' };
    const scheduled = Meeting.schedule({ tenantId, title: 'Consulta', host });
    if (!scheduled.isSuccess) throw new Error();
    const meeting = scheduled.value;
    meeting.start({ hostUserId: host.userId });
    return { meeting, host };
  }

  async function invite(
    harness: ReturnType<typeof buildHarness>,
    meeting: Meeting,
    hostUserId: string,
    invitee: { kind: 'External'; email: string } | { kind: 'Customer'; customerId: string; email: string },
  ) {
    const created = await createMeetingInvitations(
      {
        tenantId: meeting.tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        actorUserId: hostUserId,
        invitees: [invitee],
      },
      harness,
    );
    if (!created.isSuccess) throw new Error();
    const joinUrl = defined(created.value.invitations[0]).joinUrl;
    return {
      token: tokenFromJoinUrl(joinUrl),
      invitationId: defined(created.value.invitations[0]).id,
    };
  }

  // ---------- Entrar con el codigo corto (hallazgo del QA de C9) ----------

  it('unirse con el CODIGO CORTO funciona: es el unico dato que tiene quien lo recibe', async () => {
    // `GET /meetings/by-code/:code` devuelve titulo y host, nunca el id, asi que el cliente manda el
    // codigo como `meetingId`. `findByShortCode` existia pero no lo llamaba nadie: el join respondia
    // `Meeting.NotFound` SIEMPRE y el camino entero estaba muerto.
    const harness = buildHarness();
    const tenantId = u();
    const { meeting, host } = liveMeetingIn(tenantId);
    await harness.meetings.save(meeting);

    const joined = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: meeting.toSnapshot().shortCode,
        user: { userId: host.userId, displayName: 'Host' },
      },
      harness,
    );

    expect(joined.isSuccess).toBe(true);
  });

  it('un codigo de OTRA oficina no entra', async () => {
    // El fallback es tenant-scoped igual que la busqueda por id: el codigo es publico y compartible,
    // pero no cruza oficinas.
    const harness = buildHarness();
    const mine = u();
    const theirs = liveMeetingIn(u());
    await harness.meetings.save(theirs.meeting);

    const joined = await joinMeeting(
      {
        tenantId: mine,
        correlationId: u(),
        meetingId: theirs.meeting.toSnapshot().shortCode,
        user: { userId: u(), displayName: 'Intruso' },
      },
      harness,
    );

    expect(joined.isSuccess).toBe(false);
    if (!joined.isSuccess) expect(joined.error.code).toBe('Meeting.NotFound');
  });

  it('entrando por codigo, la invitacion se sigue comparando contra el id REAL', async () => {
    // Si se comparara contra lo que mando el cliente (el codigo), toda invitacion valida seria
    // rechazada al entrar por codigo.
    const harness = buildHarness();
    const tenantId = u();
    const { meeting, host } = liveMeetingIn(tenantId);
    // Bloqueada: asi el join SOLO pasa si la invitacion se valido. Sin esto el test seria vacuo.
    meeting.setLocked({ hostUserId: host.userId, locked: true });
    await harness.meetings.save(meeting);
    const { token } = await invite(harness, meeting, host.userId, { kind: 'External', email: 'x@example.test' });

    const joined = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: meeting.toSnapshot().shortCode,
        user: { userId: u(), displayName: 'Invitado' },
        invitationToken: token,
      },
      harness,
    );

    expect(joined.isSuccess).toBe(true);
  });

  it('un token emitido para un meeting no destraba otro meeting del mismo tenant', async () => {
    const harness = buildHarness();
    const tenantId = u();
    const first = liveMeetingIn(tenantId);
    const second = liveMeetingIn(tenantId);
    await harness.meetings.save(first.meeting);
    await harness.meetings.save(second.meeting);
    second.meeting.setLocked({ hostUserId: second.host.userId, locked: true });
    await harness.meetings.save(second.meeting);

    const { token } = await invite(harness, first.meeting, first.host.userId, {
      kind: 'External',
      email: 'guest@example.com',
    });

    const result = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: second.meeting.id,
        user: { userId: u(), displayName: 'Colado', actorType: 'TenantEmployee' },
        invitationToken: token,
      },
      harness,
    );

    expect(result.isSuccess).toBe(false);
  });

  it('un ticket de guest emitido para un meeting no entra a otro', async () => {
    const harness = buildHarness();
    const tenantId = u();
    const first = liveMeetingIn(tenantId);
    const second = liveMeetingIn(tenantId);
    await harness.meetings.save(first.meeting);
    await harness.meetings.save(second.meeting);

    const { token } = await invite(harness, first.meeting, first.host.userId, {
      kind: 'External',
      email: 'guest@example.com',
    });
    const resolved = await resolveInvitationToken({ token }, harness);
    if (!resolved.isSuccess) throw new Error();

    const result = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: second.meeting.id,
        user: { userId: defined(resolved.value.invitationId), displayName: 'Invitado', actorType: 'Guest' },
        guestInvitationId: defined(resolved.value.invitationId),
      },
      harness,
    );

    expect(result.isSuccess).toBe(false);
    if (!result.isSuccess) expect(result.error.code).toBe('Meeting.Invitation.NotFound');
  });

  it('un token dirigido a un usuario concreto no lo usa otro usuario', async () => {
    const harness = buildHarness();
    const tenantId = u();
    const { meeting, host } = liveMeetingIn(tenantId);
    await harness.meetings.save(meeting);
    meeting.setLocked({ hostUserId: host.userId, locked: true });
    await harness.meetings.save(meeting);
    const customerId = u();
    const invitedUserId = u();
    harness.customerPortalAccounts.link(customerId, tenantId, invitedUserId);

    const { token } = await invite(harness, meeting, host.userId, {
      kind: 'Customer',
      customerId,
      email: 'cliente@example.com',
    });

    const stranger = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: u(), displayName: 'Otro', actorType: 'CustomerPortal' },
        invitationToken: token,
      },
      harness,
    );
    expect(stranger.isSuccess).toBe(false);

    const invited = await joinMeeting(
      {
        tenantId,
        correlationId: u(),
        meetingId: meeting.id,
        user: { userId: invitedUserId, displayName: 'Invitado', actorType: 'CustomerPortal' },
        invitationToken: token,
      },
      harness,
    );
    expect(invited.isSuccess).toBe(true);
  });
});
