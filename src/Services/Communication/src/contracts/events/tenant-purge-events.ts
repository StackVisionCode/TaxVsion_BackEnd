import type { IntegrationEvent } from './integration-event.js';

/**
 * V2-F5-L11: purga de una oficina cerrada. Tenant pide la purga (`TenantPurgeRequestedIntegrationEvent`) y cada
 * servicio acusa con `TenantPurgeStepCompletedIntegrationEvent` (`[MessageIdentity]` = estos alias; Wolverine lee
 * camelCase).
 */
export const TenantPurgeEventTypes = {
  Requested: 'tenant.purge_requested.v1',
  StepCompleted: 'tenant.purge_step_completed.v1',
} as const;

/** Carpeta del servicio en src/Services, igual que en `TenantPurgeParticipants` de Tenant. */
export const COMMUNICATION_PURGE_SERVICE = 'Communication';

/** Códigos de `TenantPurgeLegalExceptions` (.NET) que Communication conserva: el consentimiento de grabación. */
export const COMMUNICATION_RETAINED_LEGAL_EXCEPTIONS: readonly string[] = ['office_audit_records'];

export interface TenantPurgeStepCompletedEvent extends IntegrationEvent {
  readonly eventType: typeof TenantPurgeEventTypes.StepCompleted;
  /** `OccurredOn` de .NET. */
  readonly occurredOn: string;
  readonly purgedTenantId: string;
  readonly purgeRunId: string;
  readonly service: typeof COMMUNICATION_PURGE_SERVICE;
  readonly completedAtUtc: string;
  readonly deletedRecords: number;
  /** Communication no borra binarios: los purga CloudStorage. */
  readonly deletedFiles: 0;
  /** Lo que conserva por decisión del dueño (`COMMUNICATION_RETAINED_LEGAL_EXCEPTIONS`). */
  readonly retainedLegalExceptions: readonly string[];
}
