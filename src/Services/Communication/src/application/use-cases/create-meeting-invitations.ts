import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../../domain/shared/result.js';
import { MeetingInvitation, type MeetingInviteeKind } from '../../domain/meetings/meeting-invitation.js';
import type { MeetingRepository } from '../ports/meeting-repository.js';
import type { IntegrationEventPublisher } from '../ports/integration-event-publisher.js';
import type { CustomerPortalAccountRepository } from '../ports/customer-portal-account-repository.js';
import type { RealtimeEmitter } from '../ports/realtime-emitter.js';
import type { TenantHostResolver } from '../ports/tenant-host-resolver.js';
import {
  MeetingEventTypes,
  type MeetingInvitationCreatedEvent,
} from '../../contracts/events/meeting-events.js';
import { MeetingSocketEvents, type MeetingInvitedDto } from '../../contracts/socket/meeting-socket-events.js';
import { MeetingEventType } from '../../domain/meetings/meeting-event-log.js';
import { recordMeetingEvent, type MeetingEventLogDeps } from './meeting-event-log-writer.js';
import { resolveUserDisplayName } from './resolve-user-display-name.js';
import type { UserDirectoryRepository } from '../ports/user-directory-repository.js';
import type { CustomerDirectoryRepository } from '../ports/customer-directory-repository.js';
import { buildMeetingJoinUrl } from './build-meeting-join-url.js';
import { config } from '../../infrastructure/config.js';
import type { EffectiveCommunicationSettings } from '../../domain/settings/effective-communication-settings.js';
import type { EffectiveSettingsResolver } from '../ports/effective-settings-resolver.js';

/**
 * D-48: la invitación vive hasta el fin previsto de la reunión más una gracia, y nunca menos que el
 * mínimo global (hoy 7 días, lo que antes era una constante). Sin fecha programada cuenta desde ahora.
 */
export function invitationTtlSeconds(input: {
  now: Date;
  scheduledForUtc: Date | null;
  effective: Pick<EffectiveCommunicationSettings, 'invitations' | 'meeting'>;
}): number {
  const minExpiry = input.now.getTime() + input.effective.invitations.minTtlHours * 3_600_000;
  const start = input.scheduledForUtc ?? input.now;
  const meetingEndWithGrace =
    start.getTime() +
    input.effective.meeting.maxDurationMinutes * 60_000 +
    input.effective.invitations.expiryGraceHours * 3_600_000;
  return Math.ceil((Math.max(minExpiry, meetingEndWithGrace) - input.now.getTime()) / 1000);
}

export interface CreateMeetingInvitationInput {
  readonly kind: MeetingInviteeKind;
  readonly userId?: string;
  /**
   * Solo Customer: su cuenta de portal tiene un UserId de Auth distinto al customerId. Se
   * resuelve aca (customerId -> userId de portal activo) para poblar InviteeUserId, de modo que
   * la lista de meetings del cliente (query por userId) muestre el meeting y el aviso realtime
   * (room `t:{tenant}:u:{userId}`) le llegue. Sin cuenta de portal activa queda solo email.
   */
  readonly customerId?: string;
  readonly email?: string;
  readonly name?: string;
  /**
   * Sala de una cita de Calendar: el enlace de respuesta del invitado. Solo viaja en el evento hacia
   * el correo; no se guarda (en Calendar queda su hash).
   */
  readonly rsvpToken?: string;
}

export interface CreateMeetingInvitationsCommand {
  readonly tenantId: string;
  readonly correlationId: string;
  readonly meetingId: string;
  readonly actorUserId: string;
  readonly invitees: readonly CreateMeetingInvitationInput[];
}

export interface CreateMeetingInvitationSummary {
  readonly id: string;
  /** MNT-01: con que tipo quedo (un "externo" con email de empleado o cliente de la oficina se invita como tal). */
  readonly inviteeKind: MeetingInviteeKind;
  /** Solo los primeros 8 chars — el token completo nunca se re-expone tras crearse. */
  readonly tokenPreview: string;
  readonly expiresAt: string;
  readonly inviteeEmail: string | null;
  readonly joinUrl: string;
}

/** MNT-01: invitado que no se volvio a invitar porque ya tiene una invitacion abierta en la reunion. */
export interface SkippedMeetingInvitee {
  readonly email: string | null;
  readonly name: string | null;
  readonly reason: 'AlreadyInvited';
}

export interface CreateMeetingInvitationsResult {
  readonly invitations: readonly CreateMeetingInvitationSummary[];
  readonly skipped: readonly SkippedMeetingInvitee[];
}

export interface CreateMeetingInvitationsDeps extends MeetingEventLogDeps {
  readonly meetings: MeetingRepository;
  /**
   * F6: nombres legibles del host y de quien invita. MNT-01: un "externo" cuyo email es de staff de la
   * oficina se invita como empleado.
   */
  readonly userDirectory?:
    | Pick<UserDirectoryRepository, 'findByUserId' | 'findActiveStaffByEmail'>
    | undefined;
  /** MNT-01: un "externo" cuyo email es de un cliente de ESTA oficina se invita como cliente. */
  readonly customerDirectory?: Pick<CustomerDirectoryRepository, 'findActiveByEmail'> | undefined;
  readonly publisher: IntegrationEventPublisher;
  readonly customerPortalAccounts: CustomerPortalAccountRepository;
  readonly tenantHostResolver: TenantHostResolver;
  readonly effectiveSettings: Pick<EffectiveSettingsResolver, 'resolve'>;
  /** Opcional (best-effort): si esta cableado, empuja `meeting.invited` al room del invitado. */
  readonly emitter?: RealtimeEmitter;
  /** F11 (E-259): tope de invitaciones por reunión (configuración). */
  readonly maxInvitationsPerMeeting: number;
}

/**
 * Host/Cohost invitan N personas a un meeting. Cada invitee genera su propio
 * MeetingInvitation (token CSPRNG + hash), sin importar si es Employee/
 * Customer (tienen cuenta Auth — el token solo destraba isLocked) o External
 * (sin cuenta — entra 100% via join-by-token + shortLivedJoinTicket, Fase
 * Backend 5). Se valida el batch completo ANTES de persistir nada, para no
 * dejar invitaciones a medias si una entrada del batch es invalida.
 */
export async function createMeetingInvitations(
  command: CreateMeetingInvitationsCommand,
  deps: CreateMeetingInvitationsDeps,
): Promise<Result<CreateMeetingInvitationsResult>> {
  if (command.invitees.length === 0) {
    return Result.fail(makeError('Meeting.Invitation.EmptyBatch', 'At least one invitee is required.'));
  }

  const meeting = await deps.meetings.findById(command.tenantId, command.meetingId);
  if (!meeting) return Result.fail(makeError('Meeting.NotFound', 'Meeting not found.'));

  const canAct = command.actorUserId === meeting.hostUserId || meeting.isCohost(command.actorUserId);
  if (!canAct) return Result.fail(makeError('Meeting.HostOnly', 'Only host or cohost can invite.'));
  const meetingSnapshot = meeting.toSnapshot();
  // F6 (T-62): a una reunion terminada, cancelada o vencida no se invita a nadie.
  if (meetingSnapshot.status !== 'Scheduled' && meetingSnapshot.status !== 'Live') {
    return Result.fail(makeError('Meeting.NotJoinable', `Meeting is ${meetingSnapshot.status}.`, { status: meetingSnapshot.status }));
  }

  const now = new Date();
  const effective = await deps.effectiveSettings.resolve(command.tenantId);
  const existing = await deps.meetings.listInvitationsByMeeting(command.tenantId, command.meetingId);
  const { invitees, skipped } = await normalizeInvitees(
    command.tenantId,
    command.invitees,
    existing,
    now,
    deps,
  );
  if (invitees.length === 0) return Result.ok({ invitations: [], skipped });

  // F11 (E-259) + D-69: sin externos permitidos (oficina o reunion) no se crea su enlace.
  if (invitees.some((i) => i.kind === 'External')) {
    if (!effective.meeting.guestsAllowed) {
      return Result.fail(
        makeError('Meeting.GuestsNotAllowed', 'This office does not allow external guests.'),
      );
    }
    if (!meetingSnapshot.guestsAllowed) {
      return Result.fail(
        makeError('Meeting.GuestsNotAllowed', 'This meeting does not allow external guests.'),
      );
    }
  }
  // F11 (E-259): tope por reunión: cada invitación puede ser un email a cualquier dirección.
  if (existing.length + invitees.length > deps.maxInvitationsPerMeeting) {
    return Result.fail(
      makeError(
        'Meeting.Invitation.LimitReached',
        `A meeting can have at most ${deps.maxInvitationsPerMeeting} invitations.`,
      ),
    );
  }
  const ttlSeconds = invitationTtlSeconds({
    now,
    scheduledForUtc: meeting.toSnapshot().scheduledForUtc,
    effective,
  });
  const issued: Array<{ invitation: MeetingInvitation; plainToken: string; rsvpToken: string | null }> = [];
  for (const invitee of invitees) {
    // Empleado: el userId de Auth ya viene del picker. Cliente: se resuelve su userId de portal
    // activo a partir del customerId (el picker de customers no expone userId). External: sin userId.
    let inviteeUserId = invitee.userId ?? null;
    if (!inviteeUserId && invitee.kind === 'Customer' && invitee.customerId) {
      const account = await deps.customerPortalAccounts.findActiveByCustomerId(invitee.customerId);
      inviteeUserId = account?.userId ?? null;
    }
    const issueResult = MeetingInvitation.issue({
      meetingId: command.meetingId,
      tenantId: command.tenantId,
      inviteeKind: invitee.kind,
      inviteeEmail: invitee.email ?? null,
      inviteeUserId,
      inviteeName: invitee.name ?? null,
      ttlSeconds,
      now,
    });
    if (!issueResult.isSuccess) return Result.fail(issueResult.error);
    issued.push({ ...issueResult.value, rsvpToken: invitee.rsvpToken ?? null });
  }

  // El link va al SUBDOMINIO del tenant (bug prod: salía app./client.taxoffix.io). Se resuelve el
  // host UNA vez por batch (cacheado). Si falla, buildMeetingJoinUrl cae al base fijo.
  const tenantHost = await deps.tenantHostResolver.resolveHost(command.tenantId);
  // TZ03-H7: la sala de una cita usa la zona de la cita; si no, la de la oficina.
  const timeZone =
    meetingSnapshot.timeZoneId ?? (await deps.tenantHostResolver.resolveTimeZone?.(command.tenantId)) ?? null;
  const nameOf = (userId: string) =>
    meetingSnapshot.participants.find((p) => p.userId === userId)?.displayName;
  const hostDisplayName = await resolveUserDisplayName(
    deps.userDirectory,
    meetingSnapshot.hostUserId,
    nameOf(meetingSnapshot.hostUserId),
  );
  const invitedByDisplayName =
    command.actorUserId === meetingSnapshot.hostUserId
      ? hostDisplayName
      : await resolveUserDisplayName(deps.userDirectory, command.actorUserId, nameOf(command.actorUserId));
  const meetingStatus: 'Scheduled' | 'Live' = meetingSnapshot.status === 'Live' ? 'Live' : 'Scheduled';
  const durationMinutes =
    meetingSnapshot.scheduledDurationMinutes ??
    meetingSnapshot.maxDurationMinutes ??
    effective.meeting.defaultDurationMinutes;

  const summaries: CreateMeetingInvitationSummary[] = [];
  for (const { invitation, plainToken, rsvpToken } of issued) {
    await deps.meetings.saveInvitation(invitation);
    const snap = invitation.toSnapshot();
    const joinUrl = buildMeetingJoinUrl({
      host: tenantHost,
      inviteeKind: snap.inviteeKind,
      meetingId: snap.meetingId,
      token: plainToken,
      fallbackBaseUrl: config.meetingInvitations.frontendBaseUrl,
      portalPathPrefix: config.meetingInvitations.portalPathPrefix,
    });

    const event: MeetingInvitationCreatedEvent = {
      eventId: randomUUID(),
      eventType: MeetingEventTypes.InvitationCreated,
      tenantId: command.tenantId,
      correlationId: command.correlationId,
      occurredOnUtc: snap.createdAtUtc.toISOString(),
      invitationId: snap.id,
      meetingId: snap.meetingId,
      inviteeKind: snap.inviteeKind,
      inviteeUserId: snap.inviteeUserId,
      inviteeEmail: snap.inviteeEmail,
      inviteeName: snap.inviteeName,
      tokenHash: snap.tokenHash,
      expiresAtUtc: snap.expiresAtUtc.toISOString(),
      joinUrl,
      meetingTitle: meetingSnapshot.title,
      meetingStatus,
      shortCode: meetingSnapshot.shortCode,
      scheduledForUtc: meetingSnapshot.scheduledForUtc ? meetingSnapshot.scheduledForUtc.toISOString() : null,
      durationMinutes,
      hostUserId: meetingSnapshot.hostUserId,
      hostDisplayName,
      timeZone,
      invitedByUserId: command.actorUserId,
      invitedByDisplayName,
      rsvpToken,
    };
    await deps.publisher.enqueue(event);
    await recordMeetingEvent(deps, {
      tenantId: command.tenantId,
      meetingId: snap.meetingId,
      type: MeetingEventType.InvitationCreated,
      actorUserId: command.actorUserId,
      targetUserId: snap.inviteeUserId,
      payload: { invitationId: snap.id, inviteeKind: snap.inviteeKind, hasEmail: snap.inviteeEmail !== null },
      correlationId: command.correlationId,
      at: snap.createdAtUtc,
    });

    // Realtime: el invitado con cuenta (Employee/Customer con portal) ve el meeting aparecer en su
    // lista sin recargar. External (sin userId) solo recibe el email — no tiene UX de meetings.
    if (deps.emitter && snap.inviteeUserId) {
      const dto: MeetingInvitedDto = {
        meetingId: snap.meetingId,
        title: meetingSnapshot.title,
        status: meetingStatus,
        invitedByUserId: command.actorUserId,
        invitedByDisplayName,
      };
      deps.emitter.emitToUser({
        tenantId: command.tenantId,
        userId: snap.inviteeUserId,
        event: MeetingSocketEvents.Invited,
        envelope: {
          eventId: randomUUID(),
          correlationId: command.correlationId,
          emittedAtUtc: now.toISOString(),
          payload: dto,
        },
      });
    }

    summaries.push({
      id: snap.id,
      inviteeKind: snap.inviteeKind,
      tokenPreview: `${plainToken.slice(0, 8)}...`,
      expiresAt: snap.expiresAtUtc.toISOString(),
      inviteeEmail: snap.inviteeEmail,
      joinUrl,
    });
  }

  return Result.ok({ invitations: summaries, skipped });
}

/**
 * MNT-01: antes de invitar, dentro de ESTA oficina (el mismo cliente puede existir en varias; cada una
 * tiene su propia ficha y aqui solo se mira la de la reunion):
 *  - un "externo" con email de staff se invita como empleado (staff + portal con el mismo email: gana
 *    el staff); con email de UN cliente, como cliente (con varios clientes con ese email queda externo);
 *  - quien ya tiene una invitacion abierta en la reunion (o se repite en el lote) no se vuelve a invitar:
 *    la misma persona, por su usuario; el correo solo cuenta para externos (y clientes sin cuenta).
 */
async function normalizeInvitees(
  tenantId: string,
  requested: readonly CreateMeetingInvitationInput[],
  existing: readonly MeetingInvitation[],
  now: Date,
  deps: CreateMeetingInvitationsDeps,
): Promise<{ invitees: CreateMeetingInvitationInput[]; skipped: SkippedMeetingInvitee[] }> {
  // Una invitación por persona, no por buzón (CAL-10): un empleado y un cliente que comparten correo
  // son dos. El correo identifica solo a un externo (o a un cliente sin cuenta, entre clientes).
  const takenUsers = new Set<string>();
  const takenEmails = new Set<string>();
  const takenCustomerEmails = new Set<string>();
  for (const invitation of existing) {
    const snap = invitation.toSnapshot();
    const open = !snap.revokedAtUtc && !snap.closedAtUtc && snap.expiresAtUtc.getTime() > now.getTime();
    if (!open) continue;
    if (snap.inviteeUserId) takenUsers.add(snap.inviteeUserId.toLowerCase());
    if (snap.inviteeEmail) takenEmails.add(emailKey(snap.inviteeEmail));
    if (snap.inviteeKind === 'Customer' && !snap.inviteeUserId && snap.inviteeEmail) {
      takenCustomerEmails.add(emailKey(snap.inviteeEmail));
    }
  }

  const invitees: CreateMeetingInvitationInput[] = [];
  const skipped: SkippedMeetingInvitee[] = [];
  for (const input of requested) {
    const invitee = await recognizeInvitee(tenantId, input, deps);
    const userId = await identityOf(invitee, deps);
    const email = invitee.email ? emailKey(invitee.email) : null;
    const duplicate = userId
      ? takenUsers.has(userId)
      : invitee.kind === 'Customer'
        ? !!email && takenCustomerEmails.has(email)
        : !!email && takenEmails.has(email);
    if (duplicate) {
      skipped.push({ email: invitee.email ?? null, name: invitee.name ?? null, reason: 'AlreadyInvited' });
      continue;
    }
    if (userId) takenUsers.add(userId);
    if (email) takenEmails.add(email);
    if (invitee.kind === 'Customer' && !userId && email) takenCustomerEmails.add(email);
    invitees.push(invitee);
  }
  return { invitees, skipped };
}

async function recognizeInvitee(
  tenantId: string,
  invitee: CreateMeetingInvitationInput,
  deps: CreateMeetingInvitationsDeps,
): Promise<CreateMeetingInvitationInput> {
  if (invitee.kind !== 'External' || !invitee.email) return invitee;
  const staff = await deps.userDirectory?.findActiveStaffByEmail?.(tenantId, invitee.email).catch(() => null);
  // Reconocerlo no le quita su enlace de respuesta.
  const rsvp = invitee.rsvpToken ? { rsvpToken: invitee.rsvpToken } : {};
  if (staff)
    return { kind: 'Employee', userId: staff.userId, email: staff.email, name: staff.displayName, ...rsvp };
  const customers =
    (await deps.customerDirectory?.findActiveByEmail?.(tenantId, invitee.email).catch(() => [])) ?? [];
  const [customer] = customers;
  if (customers.length === 1 && customer) {
    return {
      kind: 'Customer',
      customerId: customer.customerId,
      email: customer.email ?? invitee.email,
      name: customer.displayName,
      ...rsvp,
    };
  }
  return invitee;
}

/** El usuario con que queda la invitación: el del empleado o el del portal del cliente. */
async function identityOf(
  invitee: CreateMeetingInvitationInput,
  deps: CreateMeetingInvitationsDeps,
): Promise<string | null> {
  if (invitee.userId) return invitee.userId.toLowerCase();
  if (invitee.kind === 'Customer' && invitee.customerId) {
    const account = await deps.customerPortalAccounts.findActiveByCustomerId(invitee.customerId);
    return account?.userId?.toLowerCase() ?? null;
  }
  return null;
}

function emailKey(email: string): string {
  return `email:${email.trim().toLowerCase()}`;
}
