import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomBytes, randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { PrismaConversationRepository } from '../../src/infrastructure/persistence/prisma-conversation-repository.js';
import { PrismaMessageRepository } from '../../src/infrastructure/persistence/prisma-message-repository.js';
import { createTranscriptTextCipher } from '../../src/infrastructure/security/transcript-text-cipher.js';
import { configureTranscriptStorage } from '../../src/infrastructure/persistence/transcript-storage.js';
import { encryptMessageEditVersions } from '../../src/jobs/encrypt-voice-note-transcripts.js';

/** CG-05 contra SQL Server real: las versiones anteriores de un mensaje editado se guardan cifradas. */
const prisma = new PrismaClient();
const conversations = new PrismaConversationRepository(prisma);
const messages = new PrismaMessageRepository(prisma);
// Solo filas de esta oficina, creada por la prueba.
const tenantId = randomUUID();
let conversationId = '';
let sender = '';

async function textMessage(body: string): Promise<string> {
  const id = randomUUID();
  await prisma.message.create({
    data: {
      Id: id,
      ConversationId: conversationId,
      TenantId: tenantId,
      SenderId: sender,
      SenderDisplayName: 'Ana',
      Kind: 'Text',
      Body: body,
    },
  });
  return id;
}

async function edit(messageId: string, previousBody: string, revision = 1): Promise<void> {
  const message = await messages.findById(tenantId, messageId);
  if (!message) throw new Error('missing');
  await messages.recordEdit(tenantId, message, {
    revision,
    previousBody,
    editedByUserId: sender,
    editedAtUtc: new Date(),
  });
}

beforeAll(async () => {
  configureTranscriptStorage(createTranscriptTextCipher(randomBytes(32).toString('base64')));
  const conv = Conversation.startGroup({
    tenantId,
    groupId: randomUUID(),
    title: 'Message edit test',
    creator: { userId: randomUUID(), displayName: 'Ana', actorType: 'TenantEmployee' },
    members: [{ userId: randomUUID(), displayName: 'Beto', actorType: 'TenantEmployee' }],
  });
  if (!conv.isSuccess) throw new Error(conv.error.code);
  sender = conv.value.getParticipantSnapshots()[0]?.userId ?? '';
  await conversations.save(conv.value);
  conversationId = conv.value.id;
});

afterAll(async () => {
  configureTranscriptStorage(null);
  await prisma.conversation.deleteMany({ where: { TenantId: tenantId } });
  await prisma.$disconnect();
});

describe('message edit versions encryption (SQL real)', () => {
  it('stores the previous text sealed and lists it back in clear', async () => {
    const id = await textMessage('My refund account ends in 4421');
    const long = 'x'.repeat(3990);
    await edit(id, 'My refund account ends in 4421');
    await edit(id, long, 2);

    const rows = await prisma.messageEdit.findMany({
      where: { MessageId: id },
      orderBy: { Revision: 'asc' },
    });
    expect(rows.every((r) => r.PreviousBody.startsWith('tv1:'))).toBe(true);
    expect(rows[0]?.PreviousBody).not.toContain('4421');
    const versions = await messages.listEdits(tenantId, id);
    expect(versions.map((v) => v.previousBody)).toEqual(['My refund account ends in 4421', long]);
  });

  it('an old version in clear is still read, and the job seals it', async () => {
    const id = await textMessage('new text');
    await prisma.messageEdit.create({
      data: {
        Id: randomUUID(),
        MessageId: id,
        TenantId: tenantId,
        Revision: 1,
        PreviousBody: 'old text in clear',
        EditedByUserId: sender,
        EditedAtUtc: new Date(),
      },
    });
    expect((await messages.listEdits(tenantId, id))[0]?.previousBody).toBe('old text in clear');

    expect(await encryptMessageEditVersions(prisma, { tenantId })).toBe(1);

    const row = await prisma.messageEdit.findFirst({ where: { MessageId: id } });
    expect(row?.PreviousBody.startsWith('tv1:')).toBe(true);
    expect((await messages.listEdits(tenantId, id))[0]?.previousBody).toBe('old text in clear');
  });
});
