import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { RecordingSession } from '../../src/domain/recording/recording-session.js';
import { RecordingScope } from '../../src/domain/recording/recording-session-state.js';
import { TenantCommunicationSettings } from '../../src/domain/settings/tenant-communication-settings.js';
import { PrismaConversationRepository } from '../../src/infrastructure/persistence/prisma-conversation-repository.js';
import { PrismaSettingsRepository } from '../../src/infrastructure/persistence/prisma-settings-repository.js';
import { PrismaRecordingSessionRepository } from '../../src/infrastructure/persistence/prisma-recording-repository.js';
import { PrismaExpiredMessageStore } from '../../src/infrastructure/persistence/prisma-expired-message-store.js';
import { purgeExpiredTenantMessages } from '../../src/application/use-cases/chat-message-retention.js';

/**
 * CG-03 y CP-02 contra SQL Server real. Todo se limita a un tenant propio de la prueba: la purga
 * recibe ese tenant y nada más (nunca corre sobre toda la base).
 */
const prisma = new PrismaClient();
const tenantId = randomUUID();
const settings = new PrismaSettingsRepository(prisma);
const store = new PrismaExpiredMessageStore(prisma);
const recordings = new PrismaRecordingSessionRepository(prisma);
let conversationId = '';
let sender = '';

const DAY = 86_400_000;

async function message(createdAtUtc: Date, extra: Record<string, unknown> = {}): Promise<string> {
  const id = randomUUID();
  await prisma.message.create({
    data: {
      Id: id,
      ConversationId: conversationId,
      TenantId: tenantId,
      SenderId: sender,
      SenderDisplayName: 'Ana',
      Kind: 'Text',
      Body: 'Hi',
      CreatedAtUtc: createdAtUtc,
      ...extra,
    },
  });
  return id;
}

beforeAll(async () => {
  const conv = Conversation.startGroup({
    tenantId,
    groupId: randomUUID(),
    title: 'Retention test',
    creator: { userId: randomUUID(), displayName: 'Ana', actorType: 'TenantEmployee' },
    members: [{ userId: randomUUID(), displayName: 'Beto', actorType: 'TenantEmployee' }],
  });
  if (!conv.isSuccess) throw new Error(conv.error.code);
  sender = conv.value.getParticipantSnapshots()[0]?.userId ?? '';
  await new PrismaConversationRepository(prisma).save(conv.value);
  conversationId = conv.value.id;
});

afterAll(async () => {
  await prisma.recordingSession.deleteMany({ where: { TenantId: tenantId } });
  await prisma.conversation.deleteMany({ where: { TenantId: tenantId } });
  await prisma.tenantCommunicationSettings.deleteMany({ where: { TenantId: tenantId } });
  await prisma.$disconnect();
});

describe('TenantCommunicationSettings — meeting transcript (SQL real)', () => {
  it('a new office row is on and the office can turn it off', async () => {
    const office = TenantCommunicationSettings.defaults(tenantId);
    await settings.save(office);
    expect((await settings.findByTenantId(tenantId))?.toSnapshot().meetingTranscriptEnabled).toBe(true);

    office.update({ meetingTranscriptEnabled: false });
    await settings.save(office);
    expect((await settings.findByTenantId(tenantId))?.toSnapshot().meetingTranscriptEnabled).toBe(false);
  });
});

describe('chat retention (SQL real)', () => {
  it('dry run counts and keeps; real run deletes the message with its versions and transcript', async () => {
    const now = Date.now();
    const old = await message(new Date(now - 400 * DAY), {
      TranscriptText: 'old transcript',
      TranscriptState: 'Ready',
    });
    await prisma.messageEdit.create({
      data: {
        MessageId: old,
        TenantId: tenantId,
        Revision: 1,
        PreviousBody: 'Hello',
        EditedByUserId: sender,
        EditedAtUtc: new Date(now - 400 * DAY),
      },
    });
    const recent = await message(new Date(now - DAY));
    const cutoff = new Date(now - 365 * DAY);

    expect(await purgeExpiredTenantMessages(tenantId, cutoff, { store, dryRun: true })).toBe(1);
    expect(await prisma.message.count({ where: { TenantId: tenantId } })).toBe(2);

    expect(await purgeExpiredTenantMessages(tenantId, cutoff, { store })).toBe(1);
    expect(await prisma.message.findUnique({ where: { Id: old } })).toBeNull();
    expect(await prisma.messageEdit.count({ where: { MessageId: old } })).toBe(0);
    expect(await prisma.message.findUnique({ where: { Id: recent } })).not.toBeNull();
  });
});

describe('recording retention (SQL real)', () => {
  it('counts the expired ready recordings of the office for the dry run', async () => {
    const readyAt = new Date(Date.now() - 100 * DAY);
    const session = RecordingSession.request({
      tenantId,
      scope: RecordingScope.Meeting,
      scopeId: randomUUID(),
      requestedByUserId: sender,
    });
    if (!session.isSuccess) throw new Error(session.error.message);
    session.value.start({ policyAllows: true, now: new Date(readyAt.getTime() - 600_000) });
    session.value.stop(readyAt);
    session.value.beginProcessing(randomUUID());
    session.value.markReady({ now: readyAt });
    await recordings.save(session.value);

    expect(await recordings.countReadyToPurge(tenantId, new Date(Date.now() - 90 * DAY))).toBe(1);
    expect(await recordings.countReadyToPurge(tenantId, new Date(Date.now() - 120 * DAY))).toBe(0);
  });
});
