import { randomUUID } from 'node:crypto';
import type { IncomingEnvelope } from '../ports/event-consumer.js';
import type { PlatformTenantProvider } from '../ports/platform-tenant-provider.js';
import type { TenantDataPurger } from '../ports/tenant-data-purger.js';
import { readDotNetField } from '../../contracts/events/dotnet-payload.js';
import {
  COMMUNICATION_PURGE_SERVICE,
  COMMUNICATION_RETAINED_LEGAL_EXCEPTIONS,
  TenantPurgeEventTypes,
  type TenantPurgeStepCompletedEvent,
} from '../../contracts/events/tenant-purge-events.js';
import { logger } from '../../infrastructure/logger/logger.js';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * V2-F5-L11: participante de Communication en la purga de una oficina cerrada. Borra sus filas (por `TenantId`
 * explícito, en orden de FK) y acusa a Tenant en la misma transacción, por el outbox. Idempotente: un reintento
 * borra lo que quede (0 si ya no hay nada) y vuelve a acusar. Nunca purga la oficina de plataforma.
 */
export function bindTenantPurgeConsumers(
  register: (eventType: string, handler: (env: IncomingEnvelope) => Promise<void>) => void,
  deps: {
    purger: TenantDataPurger;
    platform: PlatformTenantProvider;
    clock?: () => Date;
  },
): void {
  register(TenantPurgeEventTypes.Requested, async (env) => {
    const tenantId = readGuid(env.payload, 'PurgedTenantId', 'purgedTenantId');
    const purgeRunId = readGuid(env.payload, 'PurgeRunId', 'purgeRunId');
    if (!tenantId || !purgeRunId) {
      logger.warn({ eventId: env.eventId }, 'tenant purge request without office or run; ignored');
      return;
    }
    if (env.tenantId && env.tenantId.toLowerCase() !== tenantId) {
      logger.warn(
        { eventId: env.eventId, tenantId },
        'tenant purge request with a different envelope tenant; ignored',
      );
      return;
    }
    if (tenantId === deps.platform.getPlatformTenantId().toLowerCase()) {
      logger.warn(
        { eventId: env.eventId, purgeRunId },
        'tenant purge request for the platform tenant; ignored',
      );
      return;
    }

    const result = await deps.purger.purge(tenantId, ({ deletedRecords }) =>
      buildTenantPurgeAck({
        tenantId,
        purgeRunId,
        correlationId: env.correlationId ?? '',
        deletedRecords,
        now: deps.clock?.() ?? new Date(),
      }),
    );
    logger.info(
      { tenantId, purgeRunId, deletedRecords: result.deletedRecords },
      'tenant purge step completed',
    );
  });
}

/** Acuse con los campos de `TenantPurgeStepCompletedIntegrationEvent` (.NET). */
export function buildTenantPurgeAck(input: {
  tenantId: string;
  purgeRunId: string;
  correlationId: string;
  deletedRecords: number;
  now: Date;
}): TenantPurgeStepCompletedEvent {
  const at = input.now.toISOString();
  return {
    eventId: randomUUID(),
    eventType: TenantPurgeEventTypes.StepCompleted,
    tenantId: input.tenantId,
    correlationId: input.correlationId,
    occurredOnUtc: at,
    occurredOn: at,
    purgedTenantId: input.tenantId,
    purgeRunId: input.purgeRunId,
    service: COMMUNICATION_PURGE_SERVICE,
    completedAtUtc: at,
    deletedRecords: input.deletedRecords,
    deletedFiles: 0,
    retainedLegalExceptions: [...COMMUNICATION_RETAINED_LEGAL_EXCEPTIONS],
  };
}

function readGuid(payload: Record<string, unknown>, pascal: string, camel: string): string | undefined {
  const value = readDotNetField(payload, pascal, camel);
  return typeof value === 'string' && GUID.test(value) ? value.toLowerCase() : undefined;
}
