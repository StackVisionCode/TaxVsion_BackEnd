import type { IntegrationEvent } from './integration-event.js';

export const PlatformOperatorEventTypes = {
  ActionRecorded: 'platform.operator_action.recorded.v1',
} as const;

export const PlatformOperatorActionOutcomes = {
  Succeeded: 'Succeeded',
  Denied: 'Denied',
} as const;

export type PlatformOperatorActionOutcome =
  (typeof PlatformOperatorActionOutcomes)[keyof typeof PlatformOperatorActionOutcomes];

/**
 * V2-F2-L11: acción de un operador de plataforma; Auth la guarda. Mismo contrato que
 * BuildingBlocks.Messaging...PlatformOperatorActionRecordedIntegrationEvent (Wolverine lee camelCase).
 * `tenantId` = tenant de plataforma; la oficina afectada va en `targetTenantId`. Nunca lleva contenido de oficinas.
 */
export interface PlatformOperatorActionRecordedEvent extends IntegrationEvent {
  readonly eventType: typeof PlatformOperatorEventTypes.ActionRecorded;
  /** `OccurredOn` de .NET: la fecha de la acción que guarda Auth. */
  readonly occurredOn: string;
  readonly operatorUserId: string;
  readonly action: string;
  readonly resourceType: string;
  readonly resourceId: string;
  readonly targetTenantId: string | null;
  readonly outcome: PlatformOperatorActionOutcome;
  readonly reason: string | null;
  readonly ticketId: string | null;
  readonly beforeJson: string | null;
  readonly afterJson: string | null;
  readonly isSensitiveRead: boolean;
  /** IP recortada a /24 (IPv4) o /48 (IPv6). */
  readonly ipMasked: string | null;
  readonly sourceService: 'Communication';
}
