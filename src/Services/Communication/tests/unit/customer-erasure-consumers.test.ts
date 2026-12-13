import { randomUUID } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type {
  CustomerDataEraser,
  CustomerErasureResult,
} from '../../src/application/ports/customer-data-eraser.js';
import type {
  FileDeletionRequester,
  FileDeletionTarget,
} from '../../src/application/ports/file-deletion-requester.js';
import type { IntegrationEvent } from '../../src/contracts/events/integration-event.js';
import { bindCustomerErasureConsumers } from '../../src/application/event-handlers/customer-erasure-consumers.js';
import { CustomerErasureEventTypes } from '../../src/contracts/events/customer-erasure-events.js';
import { INTENTIONALLY_IGNORED_EVENT_TYPES } from '../../src/infrastructure/rabbit/ignored-event-types.js';

// PB-07: participante de Communication en el borrado de un cliente.
const PLATFORM = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';
const NOW = new Date('2026-12-10T15:03:35.123Z');

class FakeEraser implements CustomerDataEraser {
  readonly calls: { tenantId: string; customerId: string }[] = [];
  readonly acks: IntegrationEvent[] = [];
  readonly log: string[];

  constructor(
    log: string[],
    private readonly files: readonly FileDeletionTarget[],
    private readonly result: CustomerErasureResult,
  ) {
    this.log = log;
  }

  async planFiles(): Promise<readonly FileDeletionTarget[]> {
    return this.files;
  }

  async erase(
    tenantId: string,
    customerId: string,
    ack: (result: CustomerErasureResult) => IntegrationEvent,
  ): Promise<CustomerErasureResult> {
    this.log.push('erase');
    this.calls.push({ tenantId, customerId });
    this.acks.push(ack(this.result));
    return this.result;
  }
}

class FakeFileDeletion implements FileDeletionRequester {
  readonly requests: { tenantId: string; sourceReferenceId: string; files: readonly FileDeletionTarget[] }[] =
    [];
  constructor(private readonly log: string[]) {}

  async requestDeletion(input: {
    tenantId: string;
    sourceReferenceId: string;
    reason: string;
    correlationId: string;
    files: readonly FileDeletionTarget[];
  }): Promise<void> {
    this.log.push('files');
    this.requests.push(input);
  }
}

function request(tenantId: string, customerId: string, erasureId: string): IncomingEnvelope {
  const eventId = randomUUID();
  return {
    eventId,
    eventType: CustomerErasureEventTypes.Requested,
    tenantId,
    correlationId: 'corr-erasure',
    occurredOnUtc: NOW.toISOString(),
    payload: {
      eventId,
      tenantId,
      correlationId: 'corr-erasure',
      occurredOn: NOW.toISOString(),
      customerId,
      erasureId,
      requestedByUserId: randomUUID(),
      requestedAtUtc: NOW.toISOString(),
      attempt: 1,
    },
  };
}

function setup(files: readonly FileDeletionTarget[] = []) {
  const log: string[] = [];
  const eraser = new FakeEraser(log, files, {
    anonymizedRecords: 1,
    deletedRecords: 7,
    retained: ['RecordingConsent'],
  });
  const fileDeletion = new FakeFileDeletion(log);
  const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
  bindCustomerErasureConsumers((type, handler) => handlers.set(type, handler), {
    eraser,
    fileDeletion,
    platform: { getPlatformTenantId: () => PLATFORM },
    clock: () => NOW,
  });
  const handle = handlers.get(CustomerErasureEventTypes.Requested);
  if (!handle) throw new Error('No handler for customer.erasure_requested.v1');
  return { eraser, fileDeletion, log, handle };
}

describe('CommunicationCustomerErasureConsumerTests', () => {
  it('Erases_the_customer_and_acknowledges', async () => {
    const tenant = randomUUID();
    const customer = randomUUID();
    const erasure = randomUUID();
    const file: FileDeletionTarget = {
      fileId: randomUUID(),
      ownerType: 'Communication',
      ownerId: randomUUID(),
      folderType: 'Other',
    };
    const { eraser, fileDeletion, log, handle } = setup([file]);

    await handle(request(tenant, customer, erasure));

    expect(eraser.calls).toEqual([{ tenantId: tenant, customerId: customer }]);
    // Los archivos se piden antes del borrado: un reintento repite el pedido sin daño.
    expect(log).toEqual(['files', 'erase']);
    expect(fileDeletion.requests[0]).toMatchObject({
      tenantId: tenant,
      sourceReferenceId: erasure,
      files: [file],
    });
    expect(eraser.acks[0]).toMatchObject({
      eventType: 'customer.erasure_step_completed.v1',
      tenantId: tenant,
      correlationId: 'corr-erasure',
      customerId: customer,
      erasureId: erasure,
      service: 'Communication',
      completedAtUtc: NOW.toISOString(),
      anonymizedRecords: 1,
      deletedRecords: 7,
      deletedFiles: 1,
      retained: ['RecordingConsent'],
    });
  });

  it('Ignores_the_platform_tenant_and_incomplete_requests', async () => {
    const { eraser, handle } = setup();

    await handle(request(PLATFORM, randomUUID(), randomUUID()));
    await handle(request(randomUUID(), 'not-a-guid', randomUUID()));
    const mismatched = request(randomUUID(), randomUUID(), randomUUID());
    await handle({ ...mismatched, tenantId: randomUUID() });

    expect(eraser.calls).toEqual([]);
  });

  it('Acknowledgement_from_other_services_is_ignored_on_purpose', () => {
    expect(INTENTIONALLY_IGNORED_EVENT_TYPES.has(CustomerErasureEventTypes.StepCompleted)).toBe(true);
    expect(INTENTIONALLY_IGNORED_EVENT_TYPES.has(CustomerErasureEventTypes.Requested)).toBe(false);
  });
});
