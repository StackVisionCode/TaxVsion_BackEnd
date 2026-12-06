import { afterAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { PrismaOutboxPublisher } from '../../src/infrastructure/persistence/prisma-outbox-publisher.js';
import { PlatformOperatorAudit } from '../../src/application/services/platform-operator-audit.js';

/**
 * V2-F2-L11, con SQL real: el registro del operador llega a OutboxMessage con su tipo y el payload en camelCase.
 * Todo dentro de una transacción que se deshace: el drainer nunca lo ve y Auth no guarda un registro de prueba.
 */
const prisma = new PrismaClient();
const PLATFORM_TENANT = '8f58a521-4c25-4d91-9f4e-7ad5df14c001';

class Rollback extends Error {}

afterAll(async () => {
  await prisma.$disconnect();
});

describe('PlatformOperatorAudit → OutboxMessage (SQL Server)', () => {
  it('enqueues platform.operator_action.recorded.v1 with a camelCase payload', async () => {
    const operatorUserId = randomUUID();
    const office = randomUUID();
    let eventId: string | null = null;

    await expect(
      prisma.$transaction(async (tx) => {
        const audit = new PlatformOperatorAudit({
          publisher: new PrismaOutboxPublisher(tx as unknown as PrismaClient),
          platform: { getPlatformTenantId: () => PLATFORM_TENANT },
          enabled: true,
        });
        await audit.record(
          { userId: operatorUserId, ip: '203.0.113.77', correlationId: 'integration-audit' },
          {
            action: 'communication.recording_diagnosed',
            resourceType: 'Meeting',
            resourceId: randomUUID(),
            targetTenantId: office,
            isSensitiveRead: true,
            after: { recordings: 2 },
          },
        );

        const row = await tx.outboxMessage.findFirst({
          where: {
            EventType: 'platform.operator_action.recorded.v1',
            TenantId: PLATFORM_TENANT,
            CorrelationId: 'integration-audit',
          },
          orderBy: { CreatedAtUtc: 'desc' },
        });
        expect(row).not.toBeNull();
        eventId = row?.EventId ?? null;
        const payload = JSON.parse(row?.Payload ?? '{}') as Record<string, unknown>;
        expect(payload).toMatchObject({
          eventType: 'platform.operator_action.recorded.v1',
          tenantId: PLATFORM_TENANT,
          operatorUserId,
          action: 'communication.recording_diagnosed',
          resourceType: 'Meeting',
          targetTenantId: office,
          outcome: 'Succeeded',
          isSensitiveRead: true,
          afterJson: '{"recordings":2}',
          ipMasked: '203.0.113.0/24',
          sourceService: 'Communication',
        });
        expect(payload).toHaveProperty('occurredOn');
        throw new Rollback();
      }),
    ).rejects.toBeInstanceOf(Rollback);

    expect(eventId).not.toBeNull();
    expect(await prisma.outboxMessage.findUnique({ where: { EventId: eventId ?? randomUUID() } })).toBeNull();
  });
});
