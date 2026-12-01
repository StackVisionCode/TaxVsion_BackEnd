import type { IntegrationEvent } from './integration-event.js';

export const QuotaModeEventTypes = {
  Changed: 'subscription.quota_enforcement_mode_changed.v1',
} as const;

/**
 * Inv. 08 F3: modo con que Communication hace cumplir un cupo vendible. Mismo contrato que
 * BuildingBlocks.Messaging...QuotaEnforcementModeChangedIntegrationEvent: Subscription lo proyecta y no publica un
 * add-on de un cupo que no está en `Enforce`. Va con el tenant de plataforma; `changedAtUtc` ordena los avisos.
 */
export interface QuotaEnforcementModeChangedEvent extends IntegrationEvent {
  readonly eventType: typeof QuotaModeEventTypes.Changed;
  readonly key: string;
  readonly ownerContext: string;
  readonly mode: 'Off' | 'Measure' | 'Enforce';
  readonly changedAtUtc: string;
}
