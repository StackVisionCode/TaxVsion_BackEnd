import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomBytes, randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { PrismaConversationRepository } from '../../src/infrastructure/persistence/prisma-conversation-repository.js';
import { PrismaMessageRepository } from '../../src/infrastructure/persistence/prisma-message-repository.js';
import { createTranscriptTextCipher } from '../../src/infrastructure/security/transcript-text-cipher.js';
import { configureTranscriptStorage } from '../../src/infrastructure/persistence/transcript-storage.js';
import { encryptVoiceNoteTranscripts } from '../../src/jobs/encrypt-voice-note-transcripts.js';

/** F3-01 (D-66) contra SQL Server real: la transcripción se guarda cifrada y se sigue encontrando al buscar. */
const prisma = new PrismaClient();
const conversations = new PrismaConversationRepository(prisma);
const messages = new PrismaMessageRepository(prisma);
const tenantId = randomUUID();
let conversationId = '';
let sender = '';

async function voiceNote(transcript: string): Promise<string> {
  const id = randomUUID();
  await prisma.message.create({
    data: {
      Id: id,
      ConversationId: conversationId,
      TenantId: tenantId,
      SenderId: sender,
      SenderDisplayName: 'Ana',
      Kind: 'Attachment',
      AttachmentFileId: randomUUID(),
      AudioDurationMs: 9000,
    },
  });
  const message = await messages.findById(tenantId, id);
  if (!message) throw new Error('missing');
  if (!message.setTranscript({ state: 'Ready', text: transcript, language: 'en' }).isSuccess)
    throw new Error('transcript');
  await messages.update(tenantId, message);
  return id;
}

beforeAll(async () => {
  configureTranscriptStorage(createTranscriptTextCipher(randomBytes(32).toString('base64')));
  const conv = Conversation.startGroup({
    tenantId,
    groupId: randomUUID(),
    title: 'Voice note test',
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

describe('voice note transcript encryption (SQL real)', () => {
  it('stores the transcript sealed and reads it back', async () => {
    const id = await voiceNote('Please send the W-2 form.');

    const row = await prisma.message.findUnique({ where: { Id: id } });
    expect(row?.TranscriptText?.startsWith('tv1:')).toBe(true);
    expect(row?.TranscriptText).not.toContain('W-2');
    expect((await messages.findById(tenantId, id))?.toSnapshot().transcriptText).toBe(
      'Please send the W-2 form.',
    );
  });

  it('still finds a voice note by words of its transcript', async () => {
    const id = await voiceNote('The refund arrives on Friday.');

    const found = await messages.searchByBody({
      tenantId,
      conversationId,
      query: 'REFUND arrives',
      limit: 10,
    });

    expect(found.map((m) => m.id)).toContain(id);
  });

  it('the job seals a transcript left in clear', async () => {
    const id = await voiceNote('old text');
    await prisma.message.update({ where: { Id: id }, data: { TranscriptText: 'old text in clear' } });

    expect(await encryptVoiceNoteTranscripts(prisma, { tenantId })).toBe(1);
    const row = await prisma.message.findUnique({ where: { Id: id } });
    expect(row?.TranscriptText?.startsWith('tv1:')).toBe(true);
    expect((await messages.findById(tenantId, id))?.toSnapshot().transcriptText).toBe('old text in clear');
  });
});
