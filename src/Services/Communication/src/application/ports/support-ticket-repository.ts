import type { SupportTicket, SupportTicketSnapshot } from '../../domain/support/support-ticket.js';

/** Filtros de la bandeja del agente en el servidor (consola). Nunca amplían lo que el agente ve. */
export interface SupportTicketAgentFilters {
  readonly tenantId?: string | undefined;
  readonly status?: 'Open' | 'Claimed' | 'WaitingCustomer' | 'WaitingAgent' | 'Resolved' | 'Closed' | undefined;
  readonly priority?: 'Low' | 'Normal' | 'High' | 'Urgent' | undefined;
  readonly category?: 'Billing' | 'Technical' | 'Account' | 'Other' | undefined;
  readonly assignedAgentUserId?: string | undefined;
  /** Texto dentro del asunto. */
  readonly q?: string | undefined;
  /** Apertura desde (incluida) y hasta (excluida). */
  readonly fromUtc?: Date | undefined;
  readonly toUtc?: Date | undefined;
  /** CG-11: solo una ruta (la bandeja de la oficina pide Office). */
  readonly route?: 'Office' | 'Platform' | undefined;
  /** CG-11: solo pedidos de estos clientes (staff sin `customers.view_all`). */
  readonly customerIds?: readonly string[] | undefined;
}

/** Tickets vivos agrupados por estado, prioridad y agente (conteos del Overview). */
export interface SupportTicketCountRow {
  readonly status: string;
  readonly priority: string;
  readonly assignedAgentId: string | null;
  readonly count: number;
}

/**
 * Repositorio del aggregate SupportTicket. Es el UNICO repositorio del servicio
 * cuyos queries pueden atravesar el tenant filter — el resto siempre filtra por
 * TenantId. Aca, `findByIdForAgent` acepta al agente (aunque su AgentTenantId
 * sea distinto al TenantId del ticket) siempre que el use-case lo valide antes.
 */
export interface SupportTicketRepository {
  save(ticket: SupportTicket): Promise<void>;
  findById(id: string): Promise<SupportTicket | null>;
  /** Por su conversación (única). Cubre tickets cuya conversación guarda un id de ticket distinto. */
  findByConversationId?(conversationId: string): Promise<SupportTicket | null>;
  /** Lote por id dentro de una oficina de agentes (títulos del historial). Una sola consulta. */
  findManyForAgentTenant(agentTenantId: string, ids: readonly string[]): Promise<SupportTicket[]>;
  listForCustomer(input: {
    tenantId: string;
    openedByUserId: string;
    take: number;
    skip: number;
    includeClosed?: boolean;
  }): Promise<SupportTicketSnapshot[]>;
  countForCustomer(tenantId: string, openedByUserId: string, includeClosed?: boolean): Promise<number>;
  listForAgentTenant(input: {
    agentTenantId: string;
    assignedAgentId?: string | null;
    visibleToAgentUserId?: string | null;
    take: number;
    skip: number;
    includeClosed?: boolean;
    filters?: SupportTicketAgentFilters;
  }): Promise<SupportTicketSnapshot[]>;
  countForAgentTenant(
    agentTenantId: string,
    assignedAgentId?: string | null,
    includeClosed?: boolean,
    visibleToAgentUserId?: string | null,
    filters?: SupportTicketAgentFilters,
  ): Promise<number>;
  /** Una sola consulta agrupada; sin Resolved ni Closed y con la misma visibilidad del agente. */
  summarizeForAgentTenant(input: {
    agentTenantId: string;
    visibleToAgentUserId?: string | null;
  }): Promise<SupportTicketCountRow[]>;
}
