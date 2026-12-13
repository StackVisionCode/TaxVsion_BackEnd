import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { PrismaConversationRepository } from '../../src/infrastructure/persistence/prisma-conversation-repository.js';
import { PrismaOfficeChatExportReader } from '../../src/infrastructure/persistence/prisma-office-chat-export-reader.js';

/** CP-08 contra SQL Server real: la exportación lee solo el chat de su oficina, en orden y por páginas. */
const prisma = new PrismaClient();
const conversations = new PrismaConversationRepository(prisma);
const reader = new PrismaOfficeChatExportReader(prisma);
// Solo filas de estas dos oficinas, creadas por la prueba.
const tenantId = randomUUID();
const otherTenantId = randomUUID();
let conversationId = '';

async function startGroup(tenant: string): Promise<{ id: string; sender: string }> {
  const conv = Conversation.startGroup({
    tenantId: tenant,
    groupId: randomUUID(),
    title: 'Office export test',
    creator: { userId: randomUUID(), displayName: 'Ana', actorType: 'TenantAdmin' },
    members: [{ userId: randomUUID(), displayName: 'Beto', actorType: 'TenantEmployee' }],
  });
  if (!conv.isSuccess) throw new Error(conv.error.code);
  await conversations.save(conv.value);
  return { id: conv.value.id, sender: conv.value.getParticipantSnapshots()[0]?.userId ?? '' };
}

async function message(
  tenant: string,
  conversation: string,
  sender: string,
  body: string,
  at: Date,
): Promise<void> {
  await prisma.message.create({
    data: {
      Id: randomUUID(),
      ConversationId: conversation,
      TenantId: tenant,
      SenderId: sender,
      SenderDisplayName: 'Ana',
      Kind: 'Text',
      Body: body,
      CreatedAtUtc: at,
    },
  });
}

beforeAll(async () => {
  const mine = await startGroup(tenantId);
  conversationId = mine.id;
  await message(tenantId, mine.id, mine.sender, 'second', new Date('2026-01-02T00:00:00Z'));
  await message(tenantId, mine.id, mine.sender, 'first', new Date('2026-01-01T00:00:00Z'));
  await message(tenantId, mine.id, mine.sender, 'third', new Date('2026-01-03T00:00:00Z'));
  const other = await startGroup(otherTenantId);
  await message(otherTenantId, other.id, other.sender, 'not mine', new Date('2026-01-01T00:00:00Z'));
});

afterAll(async () => {
  await prisma.message.deleteMany({ where: { TenantId: { in: [tenantId, otherTenantId] } } });
  await prisma.conversation.deleteMany({ where: { TenantId: { in: [tenantId, otherTenantId] } } });
  await prisma.$disconnect();
});

describe('PrismaOfficeChatExportReader', () => {
  it('Reads_only_the_office_chat_in_thread_order', async () => {
    expect(await reader.countMessages(tenantId)).toBe(3);

    const convs = await reader.listConversations(tenantId);
    expect(convs.map((c) => c.id)).toEqual([conversationId]);
    expect([...(convs[0]?.participantNames ?? [])].sort()).toEqual(['Ana', 'Beto']);

    const firstPage = await reader.listMessages(tenantId, 0, 2);
    const secondPage = await reader.listMessages(tenantId, 2, 2);
    expect([...firstPage, ...secondPage].map((m) => m.body)).toEqual(['first', 'second', 'third']);
  });
});
