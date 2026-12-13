import { randomUUID } from 'node:crypto';
import { describe, expect, it, vi } from 'vitest';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { Message } from '../../src/domain/conversations/message.js';
import { deleteMessage, type DeleteMessageDeps } from '../../src/application/use-cases/delete-message.js';

const u = () => randomUUID();

// F2-06 (PB-01): borrar "for everyone" manda el adjunto a la papelera y borra la transcripción.
describe('delete message attachment (PB-01)', () => {
  function setup(opts: { voiceNote?: boolean; stillUsed?: number } = {}) {
    const tenantId = u();
    const ana = u();
    const started = Conversation.startDirect({
      tenantId,
      initiator: { userId: ana, displayName: 'Ana', actorType: 'TenantEmployee' },
      recipient: { userId: u(), displayName: 'Bob', actorType: 'CustomerPortal' },
    });
    if (!started.isSuccess) throw new Error('conversation');
    const conversation = started.value;
    const fileId = u();
    const created = Message.createAttachment({
      conversationId: conversation.id,
      tenantId,
      senderId: ana,
      senderDisplayName: 'Ana',
      attachmentFileId: fileId,
      audioDurationMs: opts.voiceNote ? 12_000 : null,
    });
    if (!created.isSuccess) throw new Error('message');
    const message = created.value;
    if (opts.voiceNote) message.setTranscript({ state: 'Ready', text: 'my SSN is on the form', language: 'en' });
    const requestDeletion = vi.fn(async () => undefined);
    const deps = {
      messages: {
        findById: vi.fn(async () => message),
        update: vi.fn(async () => undefined),
        countActiveByAttachment: vi.fn(async () => opts.stillUsed ?? 0),
        deleteEdits: vi.fn(async () => undefined),
      },
      conversations: { findById: vi.fn(async () => conversation) },
      idempotency: {
        tryReserve: vi.fn(async () => ({ status: 'reserved', token: 't' })),
        release: vi.fn(async () => undefined),
        commit: vi.fn(async () => undefined),
      },
      publisher: { enqueue: vi.fn(async () => undefined) },
      fileDeletion: { requestDeletion },
    };
    const run = () =>
      deleteMessage(
        { tenantId, correlationId: 'c', clientKey: u(), messageId: message.id, actorUserId: ana, actorCanModerate: false },
        deps as unknown as DeleteMessageDeps,
      );
    return { tenantId, conversation, message, fileId, requestDeletion, run, messages: deps.messages };
  }

  it('sends the attachment to the recycle bin of CloudStorage', async () => {
    const { tenantId, conversation, message, fileId, requestDeletion, run } = setup();
    expect((await run()).isSuccess).toBe(true);
    expect(requestDeletion).toHaveBeenCalledWith(
      expect.objectContaining({
        tenantId,
        sourceReferenceId: message.id,
        reason: 'message_deleted',
        files: [{ fileId, ownerType: 'Communication', ownerId: conversation.id, folderType: 'Other' }],
      }),
    );
  });

  it('a voice note goes from VoiceNotes and loses its transcript', async () => {
    const { message, requestDeletion, run } = setup({ voiceNote: true });
    await run();
    const files = (requestDeletion.mock.calls[0] as unknown as [{ files: { folderType: string }[] }])[0].files;
    expect(files[0]?.folderType).toBe('VoiceNotes');
    expect(message.toSnapshot().transcriptText ?? null).toBeNull();
  });

  it('also deletes the edit history (the old texts)', async () => {
    const { tenantId, message, run, messages } = setup();
    await run();
    expect(messages.deleteEdits).toHaveBeenCalledWith(tenantId, message.id);
  });

  it('keeps the file while a forwarded copy still uses it', async () => {
    const { requestDeletion, run } = setup({ stillUsed: 1 });
    expect((await run()).isSuccess).toBe(true);
    expect(requestDeletion).not.toHaveBeenCalled();
  });
});
