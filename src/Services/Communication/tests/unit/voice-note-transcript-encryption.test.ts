import { describe, expect, it } from 'vitest';
import { randomBytes, randomUUID } from 'node:crypto';
import { Message } from '../../src/domain/conversations/message.js';
import type { MessageRepository } from '../../src/application/ports/message-repository.js';
import type { CallRepository } from '../../src/application/ports/call-repository.js';
import type { MeetingRepository } from '../../src/application/ports/meeting-repository.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import { bindTranscriptConsumers } from '../../src/application/event-handlers/transcript-consumers.js';
import { ChatEventTypes } from '../../src/contracts/events/chat-events.js';
import { createTranscriptTextCipher } from '../../src/infrastructure/security/transcript-text-cipher.js';
import {
  configureTranscriptStorage,
  openStoredTranscript,
  sealStoredTranscript,
} from '../../src/infrastructure/persistence/transcript-storage.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { RecordingPublisher } from '../helpers/fake-meeting-runtime.js';

// F3-01 (D-66): el texto de la nota de voz viaja cifrado por RabbitMQ y se guarda cifrado.
const key = () => randomBytes(32).toString('base64');

describe('voice note transcript cipher', () => {
  it('seals without leaving the text readable and opens it back', () => {
    const cipher = createTranscriptTextCipher(key());

    const sealed = cipher.seal('Please send the W-2.');

    expect(sealed.startsWith('tv1:')).toBe(true);
    expect(sealed).not.toContain('W-2');
    expect(cipher.open(sealed)).toBe('Please send the W-2.');
  });

  it('fails with another key instead of returning the cipher', () => {
    const sealed = createTranscriptTextCipher(key()).seal('secret');

    expect(() => createTranscriptTextCipher(key()).open(sealed)).toThrow();
  });

  it('rejects a key that is not 32 bytes', () => {
    expect(() => createTranscriptTextCipher(Buffer.from('short').toString('base64'))).toThrow();
  });
});

describe('voice note transcript storage', () => {
  it('stores sealed text and reads old plain text as is', () => {
    configureTranscriptStorage(createTranscriptTextCipher(key()));

    const stored = sealStoredTranscript('Call me tomorrow');

    expect(stored?.startsWith('tv1:')).toBe(true);
    expect(openStoredTranscript(stored ?? null)).toBe('Call me tomorrow');
    expect(openStoredTranscript('old plain text')).toBe('old plain text');
    expect(sealStoredTranscript(null)).toBeNull();
  });

  it('never hands out sealed text it cannot open', () => {
    configureTranscriptStorage(createTranscriptTextCipher(key()));
    const stored = sealStoredTranscript('hidden') ?? '';

    configureTranscriptStorage(createTranscriptTextCipher(key()));
    expect(openStoredTranscript(stored)).toBeNull();
    configureTranscriptStorage(null);
    expect(openStoredTranscript(stored)).toBeNull();
  });
});

describe('voice note transcript ready with sealed text', () => {
  it('opens the sealed text of the event before saving it on the message', async () => {
    const tenantId = randomUUID();
    const created = Message.createAttachment({
      conversationId: randomUUID(),
      tenantId,
      senderId: randomUUID(),
      senderDisplayName: 'Ana',
      attachmentFileId: randomUUID(),
      audioDurationMs: 12_000,
    });
    if (!created.isSuccess) throw new Error('voice note');
    const message = created.value;
    const cipher = createTranscriptTextCipher(key());
    const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    bindTranscriptConsumers((type, handler) => handlers.set(type, handler), {
      calls: {} as CallRepository,
      meetings: {} as MeetingRepository,
      recordingSessions: new InMemoryRecordingSessionRepository(),
      publisher: new RecordingPublisher(),
      emitter: { emitToConversation: () => undefined } as unknown as RealtimeEmitter,
      messages: {
        findById: async () => message,
        update: async () => undefined,
      } as unknown as MessageRepository,
      transcriptCipher: cipher,
    });

    const handler = handlers.get(ChatEventTypes.VoiceNoteTranscriptReady);
    if (!handler) throw new Error('handler not registered');
    await handler({
      eventId: randomUUID(),
      eventType: ChatEventTypes.VoiceNoteTranscriptReady,
      tenantId,
      correlationId: randomUUID(),
      payload: {
        messageId: message.id,
        transcriptTextCipher: cipher.seal('Please send the W-2.'),
        detectedLanguage: 'en',
      },
    } as unknown as IncomingEnvelope);

    expect(message.toSnapshot().transcriptState).toBe('Ready');
    expect(message.toSnapshot().transcriptText).toBe('Please send the W-2.');
  });
});
