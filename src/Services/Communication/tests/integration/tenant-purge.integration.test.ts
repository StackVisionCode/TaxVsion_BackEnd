import { afterAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { TenantPurgeEventTypes } from '../../src/contracts/events/tenant-purge-events.js';
import { PrismaTenantDataPurger } from '../../src/infrastructure/persistence/prisma-tenant-data-purger.js';
import { buildTenantPurgeAck } from '../../src/application/event-handlers/tenant-purge-consumers.js';

/**
 * V2-F5-L11 con SQL Server real: dos oficinas de prueba (GUID nuevos) con filas en las cadenas con FK
 * (chat, llamadas, reuniones) y en tablas sueltas. La purga de una deja la otra intacta y el acuse queda en
 * el outbox en la misma transacción. Al final se purga la segunda y se quitan los acuses de prueba.
 */
const prisma = new PrismaClient();
const purger = new PrismaTenantDataPurger(prisma);
const target = randomUUID();
const other = randomUUID();

const counted = {
  conversation: (t: string) => prisma.conversation.count({ where: { TenantId: t } }),
  conversationParticipant: (t: string) => prisma.conversationParticipant.count({ where: { TenantId: t } }),
  message: (t: string) => prisma.message.count({ where: { TenantId: t } }),
  messageReceipt: (t: string) => prisma.messageReceipt.count({ where: { TenantId: t } }),
  messageReaction: (t: string) => prisma.messageReaction.count({ where: { TenantId: t } }),
  messageLink: (t: string) => prisma.messageLink.count({ where: { TenantId: t } }),
  supportTicket: (t: string) => prisma.supportTicket.count({ where: { TenantId: t } }),
  call: (t: string) => prisma.call.count({ where: { TenantId: t } }),
  callParticipant: (t: string) => prisma.callParticipant.count({ where: { TenantId: t } }),
  meeting: (t: string) => prisma.meeting.count({ where: { TenantId: t } }),
  meetingParticipant: (t: string) => prisma.meetingParticipant.count({ where: { TenantId: t } }),
  meetingInvitation: (t: string) => prisma.meetingInvitation.count({ where: { TenantId: t } }),
  recordingSession: (t: string) => prisma.recordingSession.count({ where: { TenantId: t } }),
  notificationEntry: (t: string) => prisma.notificationEntry.count({ where: { TenantId: t } }),
  userDirectoryEntry: (t: string) => prisma.userDirectoryEntry.count({ where: { TenantId: t } }),
  quotaCounter: (t: string) => prisma.quotaCounter.count({ where: { TenantId: t } }),
  configurationAudit: (t: string) => prisma.configurationAudit.count({ where: { TenantId: t } }),
};

async function seedOffice(tenantId: string): Promise<number> {
  const userId = randomUUID();
  const conversationId = randomUUID();
  const messageId = randomUUID();
  const callId = randomUUID();
  const meetingId = randomUUID();
  const now = new Date();
  await prisma.conversation.create({
    data: {
      Id: conversationId,
      TenantId: tenantId,
      Kind: 'Support',
      UniquenessKey: `support:${randomUUID()}`,
      CreatedByUserId: userId,
    },
  });
  await prisma.conversationParticipant.create({
    data: {
      ConversationId: conversationId,
      TenantId: tenantId,
      UserId: userId,
      DisplayName: 'Ana',
      ActorType: 'TenantEmployee',
    },
  });
  await prisma.message.create({
    data: {
      Id: messageId,
      ConversationId: conversationId,
      TenantId: tenantId,
      SenderId: userId,
      SenderDisplayName: 'Ana',
      Kind: 'Text',
      Body: 'Hello https://example.com',
    },
  });
  await prisma.messageReceipt.create({
    data: { MessageId: messageId, UserId: randomUUID(), TenantId: tenantId },
  });
  await prisma.messageReaction.create({
    data: { MessageId: messageId, TenantId: tenantId, UserId: userId, Emoji: '👍' },
  });
  await prisma.messageLink.create({
    data: {
      TenantId: tenantId,
      ConversationId: conversationId,
      MessageId: messageId,
      Url: 'https://example.com',
      Domain: 'example.com',
      CreatedAtUtc: now,
    },
  });
  await prisma.supportTicket.create({
    data: {
      TenantId: tenantId,
      AgentTenantId: '8f58a521-4c25-4d91-9f4e-7ad5df14c001',
      OpenedByUserId: userId,
      ConversationId: conversationId,
      Subject: 'Purge test',
      Category: 'Other',
      Priority: 'Normal',
      Status: 'Open',
    },
  });
  await prisma.call.create({
    data: {
      Id: callId,
      TenantId: tenantId,
      Kind: 'Audio',
      Status: 'Ended',
      CallerUserId: userId,
      CalleeUserId: randomUUID(),
      RingingAtUtc: now,
    },
  });
  await prisma.callParticipant.create({
    data: {
      CallId: callId,
      TenantId: tenantId,
      UserId: userId,
      DisplayName: 'Ana',
      Role: 'Caller',
      JoinOrder: 0,
    },
  });
  await prisma.meeting.create({
    data: {
      Id: meetingId,
      TenantId: tenantId,
      Title: 'Purge test',
      Status: 'Ended',
      ShortCode: randomUUID().slice(0, 12),
      HostUserId: userId,
      CreatedByUserId: userId,
    },
  });
  await prisma.meetingParticipant.create({
    data: {
      MeetingId: meetingId,
      TenantId: tenantId,
      UserId: userId,
      DisplayName: 'Ana',
      Role: 'Host',
      Status: 'Left',
      JoinOrder: 0,
    },
  });
  await prisma.meetingInvitation.create({
    data: { MeetingId: meetingId, TenantId: tenantId, TokenHash: randomUUID(), ExpiresAtUtc: now },
  });
  await prisma.recordingSession.create({
    data: {
      TenantId: tenantId,
      Scope: 'Meeting',
      ScopeId: meetingId,
      State: 'Failed',
      RequestedByUserId: userId,
      RequestedAtUtc: now,
    },
  });
  await prisma.notificationEntry.create({
    data: {
      TenantId: tenantId,
      UserId: userId,
      Kind: 'test.purge',
      Title: 'Purge test',
      Body: 'Purge test',
      MetadataJson: '{}',
      SourceEventId: randomUUID(),
      SourceEventType: 'test.purge',
    },
  });
  await prisma.userDirectoryEntry.create({
    data: { UserId: userId, TenantId: tenantId, DisplayName: 'Ana', Email: `${userId}@example.com` },
  });
  await prisma.quotaCounter.create({
    data: { TenantId: tenantId, Key: 'meetings.minutes', PeriodKey: '2026-12-01', UpdatedAtUtc: now },
  });
  await prisma.configurationAudit.create({
    data: { TenantId: tenantId, Scope: 'TenantSettings', Key: 'chat.enabled', Reason: 'Update' },
  });
  return Object.keys(counted).length;
}

async function countsOf(tenantId: string): Promise<Record<string, number>> {
  const entries = await Promise.all(
    Object.entries(counted).map(async ([name, count]) => [name, await count(tenantId)] as const),
  );
  return Object.fromEntries(entries);
}

function purge(tenantId: string, purgeRunId: string) {
  return purger.purge(tenantId, ({ deletedRecords }) =>
    buildTenantPurgeAck({
      tenantId,
      purgeRunId,
      correlationId: 'integration-purge',
      deletedRecords,
      now: new Date(),
    }),
  );
}

afterAll(async () => {
  await purger.purge(other, () =>
    buildTenantPurgeAck({
      tenantId: other,
      purgeRunId: randomUUID(),
      correlationId: 'integration-purge',
      deletedRecords: 0,
      now: new Date(),
    }),
  );
  await prisma.outboxMessage.deleteMany({
    where: { TenantId: { in: [target, other] }, EventType: TenantPurgeEventTypes.StepCompleted },
  });
  await prisma.$disconnect();
});

describe('CommunicationTenantPurgeConsumerTests (SQL Server)', () => {
  it('Deletes_only_the_target_tenant', async () => {
    const seeded = await seedOffice(target);
    await seedOffice(other);
    const before = await countsOf(other);
    const run = randomUUID();

    const result = await purge(target, run);

    expect(result.deletedRecords).toBe(seeded);
    expect(Object.values(await countsOf(target)).every((n) => n === 0)).toBe(true);
    expect(await countsOf(other)).toEqual(before);
    const acks = await prisma.outboxMessage.findMany({
      where: { TenantId: target, EventType: TenantPurgeEventTypes.StepCompleted },
    });
    expect(acks).toHaveLength(1);
    expect(JSON.parse(acks[0]?.Payload ?? '{}')).toMatchObject({
      purgedTenantId: target,
      purgeRunId: run,
      service: 'Communication',
      deletedRecords: seeded,
    });
  });

  it('Second_request_is_harmless', async () => {
    const before = await countsOf(other);

    const result = await purge(target, randomUUID());

    expect(result.deletedRecords).toBe(0);
    expect(await countsOf(other)).toEqual(before);
  });
});
