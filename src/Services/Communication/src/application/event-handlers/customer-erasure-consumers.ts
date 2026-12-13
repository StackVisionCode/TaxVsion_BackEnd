import { randomUUID } from 'node:crypto';
import type { IncomingEnvelope } from '../ports/event-consumer.js';
import type { PlatformTenantProvider } from '../ports/platform-tenant-provider.js';
import type { CustomerDataEraser } from '../ports/customer-data-eraser.js';
import type { FileDeletionRequester } from '../ports/file-deletion-requester.js';
import { readDotNetField } from '../../contracts/events/dotnet-payload.js';
import {
  COMMUNICATION_ERASURE_SERVICE,
  CustomerErasureEventTypes,
  type CustomerErasureStepCompletedEvent,
} from '../../contracts/events/customer-erasure-events.js';
import { logger } from '../../infrastructure/logger/logger.js';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const FILE_BATCH = 200;

/**
 * PB-07: participante de Communication en "Delete client". Primero pide a CloudStorage borrar los archivos del
 * cliente (un reintento repite el pedido sin daño), después borra sus filas y acusa a Customer en la misma
 * transacción, por el outbox. Idempotente; nunca toca la oficina de plataforma.
 */
export function bindCustomerErasureConsumers(
  register: (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => void,
  deps: {
    eraser: CustomerDataEraser;
    platform: PlatformTenantProvider;
    fileDeletion?: FileDeletionRequester | undefined;
    clock?: () => Date;
  },
): void {
  register(CustomerErasureEventTypes.Requested, async (env) => {
    const tenantId = readGuid(env.payload, 'TenantId', 'tenantId') ?? readGuidValue(env.tenantId);
    const customerId = readGuid(env.payload, 'CustomerId', 'customerId');
    const erasureId = readGuid(env.payload, 'ErasureId', 'erasureId');
    if (!tenantId || !customerId || !erasureId) {
      logger.warn(
        { eventId: env.eventId },
        'customer erasure request without office, client or run; ignored',
      );
      return;
    }
    if (env.tenantId && env.tenantId.toLowerCase() !== tenantId) {
      logger.warn(
        { eventId: env.eventId, erasureId },
        'customer erasure request with a different envelope tenant; ignored',
      );
      return;
    }
    if (tenantId === deps.platform.getPlatformTenantId().toLowerCase()) {
      logger.warn(
        { eventId: env.eventId, erasureId },
        'customer erasure request for the platform tenant; ignored',
      );
      return;
    }

    const files = await deps.eraser.planFiles(tenantId, customerId);
    if (deps.fileDeletion)
      for (let i = 0; i < files.length; i += FILE_BATCH)
        await deps.fileDeletion.requestDeletion({
          tenantId,
          sourceReferenceId: erasureId,
          reason: 'customer_erased',
          correlationId: env.correlationId ?? `customer-erasure:${erasureId}`,
          files: files.slice(i, i + FILE_BATCH),
        });
    const deletedFiles = deps.fileDeletion ? files.length : 0;

    const result = await deps.eraser.erase(tenantId, customerId, (r) =>
      buildCustomerErasureAck({
        tenantId,
        customerId,
        erasureId,
        correlationId: env.correlationId ?? '',
        anonymizedRecords: r.anonymizedRecords,
        deletedRecords: r.deletedRecords,
        deletedFiles,
        retained: r.retained,
        now: deps.clock?.() ?? new Date(),
      }),
    );
    logger.info(
      { tenantId, erasureId, deletedRecords: result.deletedRecords, deletedFiles },
      'customer erasure step completed',
    );
  });
}

/** Acuse con los campos de `CustomerErasureStepCompletedIntegrationEvent` (.NET). */
export function buildCustomerErasureAck(input: {
  tenantId: string;
  customerId: string;
  erasureId: string;
  correlationId: string;
  anonymizedRecords: number;
  deletedRecords: number;
  deletedFiles: number;
  retained: readonly string[];
  now: Date;
}): CustomerErasureStepCompletedEvent {
  const at = input.now.toISOString();
  return {
    eventId: randomUUID(),
    eventType: CustomerErasureEventTypes.StepCompleted,
    tenantId: input.tenantId,
    correlationId: input.correlationId,
    occurredOnUtc: at,
    occurredOn: at,
    customerId: input.customerId,
    erasureId: input.erasureId,
    service: COMMUNICATION_ERASURE_SERVICE,
    completedAtUtc: at,
    anonymizedRecords: input.anonymizedRecords,
    deletedRecords: input.deletedRecords,
    deletedFiles: input.deletedFiles,
    retained: [...input.retained],
  };
}

function readGuid(payload: Record<string, unknown>, pascal: string, camel: string): string | undefined {
  return readGuidValue(readDotNetField(payload, pascal, camel));
}

function readGuidValue(value: unknown): string | undefined {
  return typeof value === 'string' && GUID.test(value) ? value.toLowerCase() : undefined;
}
