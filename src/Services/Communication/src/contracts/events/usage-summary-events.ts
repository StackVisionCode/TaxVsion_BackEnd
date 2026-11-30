import type { IntegrationEvent } from './integration-event.js';

export const UsageSummaryEventTypes = {
  Changed: 'subscription.usage_summary_changed.v1',
} as const;

/**
 * Consumo de una clave en un período, desde el libro de Communication. Mismo contrato que
 * BuildingBlocks.Messaging...TenantUsageSummaryChangedIntegrationEvent: Subscription lo proyecta para
 * `GET /subscriptions/me/usage`. Solo informa; no lleva el límite ni datos personales.
 */
export interface TenantUsageSummaryChangedEvent extends IntegrationEvent {
  readonly eventType: typeof UsageSummaryEventTypes.Changed;
  readonly key: string;
  /** Fecha de inicio (`yyyy-MM-dd`) o `ongoing` en concurrencia. */
  readonly periodKey: string;
  readonly periodStartUtc: string;
  /** Inicio del período siguiente; null en concurrencia. */
  readonly periodEndUtc: string | null;
  readonly used: number;
  readonly reserved: number;
  readonly sequence: number;
  readonly measuredAtUtc: string;
}
