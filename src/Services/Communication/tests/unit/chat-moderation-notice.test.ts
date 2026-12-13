import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { deleteMessage, type DeleteMessageDeps } from '../../src/application/use-cases/delete-message.js';

const u = () => randomUUID();

// F3-04 (CG-01): si borra alguien que no participa en el chat, el hilo lo dice.
describe('chat moderation notice (CG-01)', () => {
  function setup() {
    const tenantId = u();
    const ana = u();
    const started = Conversation.startDirect({
      tenantId,
      initiator: { userId: ana, displayName: 'Ana', actorType: 'TenantEmployee' },
      recipient: { userId: u(), displayName: 'Leo', actorType: 'TenantEmployee' },
    });
    if (!started.isSuccess) throw new Error('conversation');
    const conversation = started.value;
    const sent = conversation.sendText({ senderId: ana, body: 'W-2 attached' });
    if (!sent.isSuccess) throw new Error(sent.error.code);
    const message = sent.value;
    const save = vi.fn(async () => undefined);
    const deps = {
      messages: { findById: vi.fn(async () => message), update: vi.fn(async () => undefined) },
      conversations: { findById: vi.fn(async () => conversation), save },
      idempotency: {
        tryReserve: vi.fn(async () => ({ status: 'reserved', token: 't' })),
        release: vi.fn(async () => undefined),
        commit: vi.fn(async () => undefined),
      },
      publisher: { enqueue: vi.fn(async () => undefined) },
    };
    const run = (actorUserId: string) =>
      deleteMessage(
        { tenantId, correlationId: 'c', clientKey: u(), messageId: message.id, actorUserId, actorCanModerate: true },
        deps as unknown as DeleteMessageDeps,
      );
    return { ana, conversation, save, run };
  }

  it('an office admin outside the chat leaves a visible notice', async () => {
    const { conversation, save, run } = setup();
    const append = vi.spyOn(conversation, 'appendSystemMessage');

    expect((await run(u())).isSuccess).toBe(true);

    expect(append).toHaveBeenCalledWith(expect.objectContaining({ body: 'A message was removed by an office admin' }));
    expect(save).toHaveBeenCalledWith(conversation);
  });

  it('the sender deleting their own message adds no notice', async () => {
    const { ana, conversation, save, run } = setup();
    const append = vi.spyOn(conversation, 'appendSystemMessage');

    await run(ana);

    expect(append).not.toHaveBeenCalled();
    expect(save).not.toHaveBeenCalled();
  });
});
