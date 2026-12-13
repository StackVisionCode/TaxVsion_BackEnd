import { randomUUID } from 'node:crypto';
import { Result, makeError } from '../shared/result.js';
import {
  SupportCategory,
  SupportPriority,
  SupportRoute,
  SupportStatus,
  isTerminalSupport,
} from './support-enums.js';

export interface SupportTicketSnapshot {
  readonly id: string;
  readonly tenantId: string;
  readonly agentTenantId: string;
  readonly openedByUserId: string;
  readonly assignedAgentId: string | null;
  readonly conversationId: string;
  readonly subject: string;
  readonly category: SupportCategory;
  readonly priority: SupportPriority;
  readonly status: SupportStatus;
  readonly openedAtUtc: Date;
  readonly claimedAtUtc: Date | null;
  readonly resolvedAtUtc: Date | null;
  readonly closedAtUtc: Date | null;
  readonly updatedAtUtc: Date;
  /** CG-11: sin valor (tickets viejos) = Platform. */
  readonly route?: SupportRoute;
  /** Cliente del portal que lo abrió; null si lo abrió el staff. */
  readonly customerId?: string | null;
}

export class SupportTicket {
  private constructor(private state: SupportTicketSnapshot) {}

  static rehydrate(snapshot: SupportTicketSnapshot): SupportTicket {
    return new SupportTicket(snapshot);
  }

  static open(input: {
    /** El mismo id que guarda la conversación del ticket. Sin valor, uno nuevo. */
    id?: string;
    tenantId: string;
    agentTenantId: string;
    openedByUserId: string;
    conversationId: string;
    subject: string;
    category?: SupportCategory;
    priority?: SupportPriority;
    route?: SupportRoute;
    customerId?: string | null;
    now?: Date;
  }): Result<SupportTicket> {
    if (input.subject.trim().length === 0) {
      return Result.fail(makeError('Support.MissingSubject', 'Subject is required.'));
    }
    const route = input.route ?? SupportRoute.Platform;
    // Office: lo atiende la misma oficina del cliente; solo lo abre un cliente del portal.
    if (route === SupportRoute.Office) {
      if (input.tenantId !== input.agentTenantId) {
        return Result.fail(makeError('Support.OfficeRouteSameTenant', 'Office requests stay in the office.'));
      }
      if (!input.customerId) {
        return Result.fail(makeError('Support.OfficeRouteForClientsOnly', 'Only clients send requests to their office.'));
      }
    } else if (input.tenantId === input.agentTenantId) {
      return Result.fail(
        makeError(
          'Support.SameTenant',
          'Support tickets must span customer tenant and platform tenant.',
        ),
      );
    }
    const now = input.now ?? new Date();
    return Result.ok(
      new SupportTicket({
        id: input.id ?? randomUUID(),
        tenantId: input.tenantId,
        agentTenantId: input.agentTenantId,
        openedByUserId: input.openedByUserId,
        assignedAgentId: null,
        conversationId: input.conversationId,
        subject: input.subject.trim().slice(0, 200),
        category: input.category ?? SupportCategory.Other,
        priority: input.priority ?? SupportPriority.Normal,
        status: SupportStatus.Open,
        openedAtUtc: now,
        claimedAtUtc: null,
        resolvedAtUtc: null,
        closedAtUtc: null,
        updatedAtUtc: now,
        route,
        customerId: input.customerId ?? null,
      }),
    );
  }

  claim(input: { agentUserId: string; now?: Date }): Result<void> {
    if (this.state.status !== SupportStatus.Open) {
      return Result.fail(makeError('Support.InvalidTransition', `Cannot claim from ${this.state.status}.`));
    }
    const now = input.now ?? new Date();
    this.state = {
      ...this.state,
      assignedAgentId: input.agentUserId,
      status: SupportStatus.Claimed,
      claimedAtUtc: now,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  reassign(input: { newAgentUserId: string; now?: Date }): Result<void> {
    if (this.state.status !== SupportStatus.Claimed && this.state.status !== SupportStatus.WaitingCustomer && this.state.status !== SupportStatus.WaitingAgent) {
      return Result.fail(makeError('Support.InvalidTransition', `Cannot reassign from ${this.state.status}.`));
    }
    const now = input.now ?? new Date();
    this.state = {
      ...this.state,
      assignedAgentId: input.newAgentUserId,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  markWaitingCustomer(now: Date = new Date()): Result<void> {
    if (this.state.assignedAgentId === null) {
      return Result.fail(makeError('Support.NotAssigned', 'Ticket must be claimed first.'));
    }
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.Terminal', 'Ticket is terminal.'));
    }
    this.state = { ...this.state, status: SupportStatus.WaitingCustomer, updatedAtUtc: now };
    return Result.okVoid();
  }

  markWaitingAgent(now: Date = new Date()): Result<void> {
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.Terminal', 'Ticket is terminal.'));
    }
    this.state = { ...this.state, status: SupportStatus.WaitingAgent, updatedAtUtc: now };
    return Result.okVoid();
  }

  resolve(input: { byUserId: string; isAgent: boolean; now?: Date }): Result<void> {
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.AlreadyTerminal', `Already ${this.state.status}.`));
    }
    if (input.isAgent && this.state.assignedAgentId !== input.byUserId) {
      return Result.fail(
        makeError('Support.NotAssignedAgent', 'Only the assigned agent can resolve as agent.'),
      );
    }
    if (!input.isAgent && input.byUserId !== this.state.openedByUserId) {
      return Result.fail(
        makeError('Support.NotOpener', 'Only the opener can resolve as customer.'),
      );
    }
    const now = input.now ?? new Date();
    this.state = { ...this.state, status: SupportStatus.Resolved, resolvedAtUtc: now, updatedAtUtc: now };
    return Result.okVoid();
  }

  close(input: { byUserId: string; isPlatformAdmin: boolean; now?: Date }): Result<void> {
    if (this.state.status === SupportStatus.Closed) return Result.okVoid();
    if (
      !input.isPlatformAdmin &&
      input.byUserId !== this.state.openedByUserId &&
      input.byUserId !== this.state.assignedAgentId
    ) {
      return Result.fail(
        makeError('Support.CloseForbidden', 'Only opener, assigned agent or PlatformAdmin can close.'),
      );
    }
    const now = input.now ?? new Date();
    this.state = {
      ...this.state,
      status: SupportStatus.Closed,
      closedAtUtc: now,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  escalate(input: {
    escalatedByUserId: string;
    newPriority: SupportPriority;
    now?: Date;
  }): Result<{ previousPriority: SupportPriority }> {
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.Terminal', 'Cannot escalate a terminal ticket.'));
    }
    if (this.state.priority === input.newPriority) {
      return Result.fail(makeError('Support.SamePriority', 'New priority is the same as current.'));
    }
    const previousPriority = this.state.priority;
    const now = input.now ?? new Date();
    this.state = { ...this.state, priority: input.newPriority, updatedAtUtc: now };
    return Result.ok({ previousPriority });
  }

  reopen(input: {
    reopenedByUserId: string;
    isPlatformAdmin: boolean;
    now?: Date;
  }): Result<void> {
    if (this.state.status !== SupportStatus.Resolved && this.state.status !== SupportStatus.Closed) {
      return Result.fail(makeError('Support.NotTerminal', `Cannot reopen from ${this.state.status}.`));
    }
    const isAssignedAgent = input.reopenedByUserId === this.state.assignedAgentId;
    const isOpener = input.reopenedByUserId === this.state.openedByUserId;
    if (!isOpener && !isAssignedAgent && !input.isPlatformAdmin) {
      return Result.fail(
        makeError('Support.ReopenForbidden', 'Only opener, assigned agent, or PlatformAdmin can reopen.'),
      );
    }
    const now = input.now ?? new Date();
    const nextStatus = this.state.assignedAgentId ? SupportStatus.Claimed : SupportStatus.Open;
    this.state = {
      ...this.state,
      status: nextStatus,
      resolvedAtUtc: null,
      closedAtUtc: null,
      updatedAtUtc: now,
    };
    return Result.okVoid();
  }

  // ------------------------------------------------------------------
  // Retiro (offboarding) por SISTEMA: sin actor, lo dispara el consumer de `auth.user.offboarded.v1`.
  // ------------------------------------------------------------------

  /** Un ticket abierto pasa a otro staff de la misma oficina (sucesor o admin). Solo no terminales. */
  transferOwnershipBySystem(input: { newOpenerUserId: string; now?: Date }): Result<{ previousOpenerUserId: string }> {
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.Terminal', 'Ticket is terminal.'));
    }
    const previousOpenerUserId = this.state.openedByUserId;
    if (previousOpenerUserId === input.newOpenerUserId) {
      return Result.fail(makeError('Support.NoOp', 'Ticket already belongs to that user.'));
    }
    this.state = { ...this.state, openedByUserId: input.newOpenerUserId, updatedAtUtc: input.now ?? new Date() };
    return Result.ok({ previousOpenerUserId });
  }

  /** El agente asignado se retiro: el ticket vuelve a la cola (Open, sin agente). Solo no terminales. */
  releaseAgentBySystem(input: { now?: Date } = {}): Result<{ previousAgentId: string }> {
    const previousAgentId = this.state.assignedAgentId;
    if (!previousAgentId) return Result.fail(makeError('Support.NotAssigned', 'Ticket has no assigned agent.'));
    if (isTerminalSupport(this.state.status)) {
      return Result.fail(makeError('Support.Terminal', 'Ticket is terminal.'));
    }
    this.state = {
      ...this.state,
      assignedAgentId: null,
      status: SupportStatus.Open,
      claimedAtUtc: null,
      updatedAtUtc: input.now ?? new Date(),
    };
    return Result.ok({ previousAgentId });
  }

  toSnapshot(): SupportTicketSnapshot {
    return this.state;
  }

  get id(): string {
    return this.state.id;
  }
  get tenantId(): string {
    return this.state.tenantId;
  }
  get agentTenantId(): string {
    return this.state.agentTenantId;
  }
  get openedByUserId(): string {
    return this.state.openedByUserId;
  }
  get assignedAgentId(): string | null {
    return this.state.assignedAgentId;
  }
  get status(): SupportStatus {
    return this.state.status;
  }
  get conversationId(): string {
    return this.state.conversationId;
  }
  get route(): SupportRoute {
    return this.state.route ?? SupportRoute.Platform;
  }
  get customerId(): string | null {
    return this.state.customerId ?? null;
  }

  /** Pedido de un cliente a TaxOffix: sus archivos no llegan a TaxOffix (CG-11). */
  private get isClientRequestToPlatform(): boolean {
    return this.route === SupportRoute.Platform && this.customerId !== null;
  }

  /** Puede este usuario adjuntar en el chat del ticket. El cliente no adjunta en lo que va a TaxOffix. */
  acceptsAttachmentsFrom(userId: string): boolean {
    return !(this.isClientRequestToPlatform && userId === this.state.openedByUserId);
  }

  /** El lado de soporte de TaxOffix no abre archivos de un pedido de cliente. */
  get withholdsClientFilesFromSupport(): boolean {
    return this.isClientRequestToPlatform;
  }

  /** Quien escribe atiende el ticket: el marcador de soporte o, en la oficina, cualquier staff que no lo abrió. */
  isSupportSideSender(userId: string): boolean {
    if (userId === this.state.agentTenantId) return true;
    return this.route === SupportRoute.Office && userId !== this.state.openedByUserId;
  }

  /**
   * Puede el actor acceder a este ticket? Regla:
   *   - El opener siempre puede (tenant match).
   *   - El agente asignado siempre puede (aunque venga desde AgentTenantId).
   *   - Un actor con `communication.support.agent` que aun no reclamo puede
   *     LEER (para tomarlo). El caller pasa esa señal.
   *   - PlatformAdmin siempre puede.
   */
  canBeAccessedBy(input: {
    actorUserId: string;
    actorTenantId: string;
    actorHasAgentPermission: boolean;
    isPlatformAdmin: boolean;
  }): boolean {
    // Lo que el cliente manda a su oficina no sale de la oficina (ni a un supervisor de TaxOffix).
    if (this.route === SupportRoute.Office && input.actorTenantId !== this.state.tenantId) return false;
    if (input.isPlatformAdmin) return true;
    if (input.actorUserId === this.state.openedByUserId && input.actorTenantId === this.state.tenantId) {
      return true;
    }
    if (input.actorUserId === this.state.assignedAgentId && input.actorTenantId === this.state.agentTenantId) {
      return true;
    }
    if (
      input.actorHasAgentPermission &&
      input.actorTenantId === this.state.agentTenantId &&
      this.state.status === SupportStatus.Open &&
      this.state.assignedAgentId === null
    ) {
      return true;
    }
    return false;
  }

  /**
   * Leer el chat del ticket (V2-F2-L11): quien lo abrió, el agente asignado, un agente si sigue abierto y sin
   * asignar (para decidir si lo toma) y, fuera de eso, solo quien tiene `platform.support.supervise`.
   */
  canReadMessages(input: {
    actorUserId: string;
    actorTenantId: string;
    actorHasAgentPermission: boolean;
    actorCanSupervise: boolean;
  }): boolean {
    return this.canBeAccessedBy({ ...input, isPlatformAdmin: input.actorCanSupervise });
  }

  /** El actor es quien abrió el ticket (su propio chat). */
  isOpenedBy(actorUserId: string, actorTenantId: string): boolean {
    return actorUserId === this.state.openedByUserId && actorTenantId === this.state.tenantId;
  }
}
