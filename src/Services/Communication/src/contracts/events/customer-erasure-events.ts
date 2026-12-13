import type { IntegrationEvent } from './integration-event.js';

/**
 * PB-07: borrado de un cliente ("Delete client"). Customer lo pide (`CustomerErasureRequestedIntegrationEvent`) y
 * cada servicio acusa con `CustomerErasureStepCompletedIntegrationEvent` (`[MessageIdentity]` = estos alias;
 * Wolverine lee camelCase).
 */
export const CustomerErasureEventTypes = {
  Requested: 'customer.erasure_requested.v1',
  StepCompleted: 'customer.erasure_step_completed.v1',
} as const;

/** Carpeta del servicio en src/Services, igual que en la lista de participantes de Customer. */
export const COMMUNICATION_ERASURE_SERVICE = 'Communication';

/** Lo que Communication conserva al borrar un cliente. */
export const CustomerErasureRetained = {
  /** Constancia de consentimiento de grabación: solo el id de usuario y la respuesta. */
  RecordingConsent: 'RecordingConsent',
  /** Grabación o transcript de una reunión con otros clientes: no se borra por uno solo. */
  SharedMeetingRecording: 'SharedMeetingRecording',
} as const;

export interface CustomerErasureStepCompletedEvent extends IntegrationEvent {
  readonly eventType: typeof CustomerErasureEventTypes.StepCompleted;
  /** `OccurredOn` de .NET. */
  readonly occurredOn: string;
  readonly customerId: string;
  readonly erasureId: string;
  readonly service: typeof COMMUNICATION_ERASURE_SERVICE;
  readonly completedAtUtc: string;
  readonly anonymizedRecords: number;
  readonly deletedRecords: number;
  /** Archivos cuyo borrado se pidió a CloudStorage (papelera y purga). */
  readonly deletedFiles: number;
  readonly retained: readonly string[];
}
