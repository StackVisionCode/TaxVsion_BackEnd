import type { IntegrationEvent } from '../../contracts/events/integration-event.js';

export interface TenantPurgeResult {
  readonly deletedRecords: number;
}

/** V2-F5-L11: borra los datos de una oficina en la base de Communication. */
export interface TenantDataPurger {
  /** Borra las filas de `tenantId` y encola el evento que arma `ack` en la misma transacción. */
  purge(tenantId: string, ack: (result: TenantPurgeResult) => IntegrationEvent): Promise<TenantPurgeResult>;
}
