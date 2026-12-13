import type { IntegrationEvent } from '../../contracts/events/integration-event.js';
import type { FileDeletionTarget } from './file-deletion-requester.js';

export interface CustomerErasureResult {
  readonly anonymizedRecords: number;
  readonly deletedRecords: number;
  readonly retained: readonly string[];
}

/** PB-07: borra de la base de Communication lo de un cliente de una oficina. */
export interface CustomerDataEraser {
  /** Archivos del cliente en CloudStorage (adjuntos, grabaciones, transcripts) que hay que mandar a borrar. */
  planFiles(tenantId: string, customerId: string): Promise<readonly FileDeletionTarget[]>;
  /** Borra las filas del cliente y encola el evento que arma `ack` en la misma transacción. */
  erase(
    tenantId: string,
    customerId: string,
    ack: (result: CustomerErasureResult) => IntegrationEvent,
  ): Promise<CustomerErasureResult>;
}
