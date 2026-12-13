import { describe, expect, it, vi } from 'vitest';
import {
  purgeExpiredTenantMessages,
  type ExpiredMessageStore,
} from '../../src/application/use-cases/chat-message-retention.js';

// F2-02 (CP-15): la purga por antigüedad manda a la papelera los archivos de los mensajes que borra.
describe('chat message retention (CP-15)', () => {
  const tenantId = 't-1';
  const cutoff = new Date('2026-01-01T00:00:00Z');

  function setup(attachments: Awaited<ReturnType<ExpiredMessageStore['listExpiredAttachments']>>, stillUsed: string[] = []) {
    const steps: string[] = [];
    const store: ExpiredMessageStore = {
      listExpiredAttachments: vi.fn(async () => attachments),
      fileIdsStillUsed: vi.fn(async () => new Set(stillUsed)),
      deleteExpired: vi.fn(async () => {
        steps.push('delete');
        return 7;
      }),
      countExpired: vi.fn(async () => 7),
    };
    const requestDeletion = vi.fn(async () => {
      steps.push('request');
    });
    return { store, requestDeletion, steps };
  }

  it('asks CloudStorage to bin the files before deleting the messages', async () => {
    const { store, requestDeletion, steps } = setup([
      { conversationId: 'c-1', fileId: 'f-doc', audioDurationMs: null },
      { conversationId: 'c-2', fileId: 'f-voice', audioDurationMs: 9_000 },
    ]);

    const purged = await purgeExpiredTenantMessages(tenantId, cutoff, { store, fileDeletion: { requestDeletion } });

    expect(purged).toBe(7);
    expect(steps).toEqual(['request', 'delete']);
    expect(requestDeletion).toHaveBeenCalledWith(
      expect.objectContaining({
        tenantId,
        reason: 'retention',
        files: [
          { fileId: 'f-doc', ownerType: 'Communication', ownerId: 'c-1', folderType: 'Other' },
          { fileId: 'f-voice', ownerType: 'Communication', ownerId: 'c-2', folderType: 'VoiceNotes' },
        ],
      }),
    );
  });

  it('keeps a file that a newer forwarded message still uses', async () => {
    const { store, requestDeletion } = setup(
      [
        { conversationId: 'c-1', fileId: 'f-kept', audioDurationMs: null },
        { conversationId: 'c-1', fileId: 'f-gone', audioDurationMs: null },
      ],
      ['f-kept'],
    );

    await purgeExpiredTenantMessages(tenantId, cutoff, { store, fileDeletion: { requestDeletion } });

    const files = (requestDeletion.mock.calls[0] as unknown as [{ files: { fileId: string }[] }])[0].files;
    expect(files.map((f) => f.fileId)).toEqual(['f-gone']);
  });

  it('without attachments it only deletes the messages', async () => {
    const { store, requestDeletion, steps } = setup([]);
    await purgeExpiredTenantMessages(tenantId, cutoff, { store, fileDeletion: { requestDeletion } });
    expect(requestDeletion).not.toHaveBeenCalled();
    expect(steps).toEqual(['delete']);
  });

  // CP-02 (D-11): en simulación solo cuenta lo que borraría.
  it('in dry run it counts the expired messages and deletes nothing', async () => {
    const { store, requestDeletion, steps } = setup([{ conversationId: 'c-1', fileId: 'f-doc', audioDurationMs: null }]);

    const counted = await purgeExpiredTenantMessages(tenantId, cutoff, { store, fileDeletion: { requestDeletion }, dryRun: true });

    expect(counted).toBe(7);
    expect(requestDeletion).not.toHaveBeenCalled();
    expect(steps).toEqual([]);
  });
});
