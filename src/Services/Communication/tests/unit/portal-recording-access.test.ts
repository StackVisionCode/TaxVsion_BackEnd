import { describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { callRecordingViewers, portalSeesRecordings } from '../../src/application/services/recording-visibility.js';
import { authorizeConversationAttachment } from '../../src/application/use-cases/authorize-conversation-attachment.js';
import { getMessages } from '../../src/application/use-cases/get-messages.js';
import { listConversationContent } from '../../src/application/use-cases/list-conversation-content.js';
import { markRecordingFileAvailable } from '../../src/application/use-cases/recording-lifecycle.js';
import { bindTranscriptConsumers } from '../../src/application/event-handlers/transcript-consumers.js';
import type { IncomingEnvelope } from '../../src/application/ports/event-consumer.js';
import type { RealtimeEmitter } from '../../src/application/ports/realtime-emitter.js';
import type { ConversationRepository } from '../../src/application/ports/conversation-repository.js';
import { Conversation } from '../../src/domain/conversations/conversation.js';
import { SYSTEM_SENDER_ID } from '../../src/domain/conversations/message.js';
import { RecordingScope, RecordingSessionState } from '../../src/domain/recording/recording-session-state.js';
import { createFakeProjectionRepository, fakeSnapshot } from '../helpers/fake-user-permissions-projection-repository.js';
import { InMemoryRecordingSessionRepository } from '../helpers/fake-recording-session-repository.js';
import { RecordingPublisher } from '../helpers/fake-meeting-runtime.js';
import { callWith, entitiesOf, sessionWith } from '../helpers/recording-file-library.js';

const u = () => randomUUID();
const tenantId = u();
const staffId = u();
const clientId = u();

/** Interruptor de la oficina y permiso del cliente (`portal.recordings.view`). */
function access(opts: { office?: boolean; allowed?: boolean; active?: boolean } = {}) {
  return {
    effectiveSettings: { resolve: async () => ({ recording: { visibleInPortal: opts.office ?? true } }) as never },
    userPermissions: createFakeProjectionRepository([
      fakeSnapshot({ userId: staffId }),
      fakeSnapshot({
        userId: clientId,
        actorType: 'CustomerPortal',
        isActive: opts.active ?? true,
        permissions: opts.allowed ? ['portal.recordings.view'] : [],
      }),
    ]),
  };
}

const clientCall = () => callWith({ tenantId, callerUserId: staffId, calleeUserId: clientId, calleeCustomerId: u() });

describe('portalSeesRecordings', () => {
  const client = { tenantId, userId: clientId, actorType: 'CustomerPortal' };

  it('el cliente necesita su permiso y el interruptor de la oficina', async () => {
    expect(await portalSeesRecordings(client, access({ allowed: true }))).toBe(true);
    expect(await portalSeesRecordings(client, access({ allowed: false }))).toBe(false);
    expect(await portalSeesRecordings(client, access({ allowed: true, office: false }))).toBe(false);
    expect(await portalSeesRecordings(client, access({ allowed: true, active: false }))).toBe(false);
    expect(await portalSeesRecordings({ ...client, userId: u() }, access({ allowed: true }))).toBe(false);
  });

  it('al personal no se le exige', async () => {
    expect(await portalSeesRecordings({ tenantId, userId: staffId, actorType: 'TenantEmployee' }, access({ office: false }))).toBe(true);
  });
});

describe('aviso de grabación lista', () => {
  it('solo incluye al cliente con acceso', async () => {
    const snap = clientCall().toSnapshot();
    expect(await callRecordingViewers(snap, access({ allowed: true }))).toEqual([staffId, clientId]);
    expect(await callRecordingViewers(snap, access())).toEqual([staffId]);
    expect(await callRecordingViewers(snap, undefined)).toEqual([staffId]);
  });

  it('una llamada interna avisa a los dos', async () => {
    const other = u();
    const call = callWith({ tenantId, callerUserId: staffId, calleeUserId: other });
    expect(await callRecordingViewers(call.toSnapshot(), access())).toEqual([staffId, other]);
  });

  it('el evento lleva a quién avisar', async () => {
    const call = clientCall();
    const recordingSessions = new InMemoryRecordingSessionRepository();
    const publisher = new RecordingPublisher();
    const fileId = u();
    await recordingSessions.save(
      sessionWith({ tenantId, scope: RecordingScope.Call, scopeId: call.id, state: RecordingSessionState.Processing, fileId }),
    );

    await markRecordingFileAvailable({ tenantId, fileId }, { ...entitiesOf(call), recordingSessions, publisher, ...access() });

    const ready = publisher.events.find((e) => e.eventType === 'communication.call.recording_ready.v1');
    expect(ready).toMatchObject({ notifyUserIds: [staffId] });
  });
});

describe('transcript de la llamada en el chat', () => {
  function chat() {
    const started = Conversation.startDirect({
      tenantId,
      initiator: { userId: staffId, displayName: 'Ana', actorType: 'TenantEmployee' },
      recipient: { userId: clientId, displayName: 'Bob', actorType: 'CustomerPortal' },
    });
    if (!started.isSuccess) throw new Error('conversation');
    return started.value;
  }

  async function postedWhen(allowed: boolean): Promise<number> {
    const conversation = chat();
    const call = clientCall();
    const snapshot = { ...call.toSnapshot(), conversationId: conversation.id };
    Object.defineProperty(call, 'toSnapshot', { value: () => snapshot });
    let posted = 0;
    const handlers = new Map<string, (env: IncomingEnvelope) => Promise<void>>();
    bindTranscriptConsumers((type, handler) => handlers.set(type, handler), {
      ...entitiesOf(call),
      recordingSessions: new InMemoryRecordingSessionRepository(),
      publisher: new RecordingPublisher(),
      emitter: { emitToCall: () => undefined, emitToConversation: () => (posted += 1) } as unknown as RealtimeEmitter,
      conversations: { findById: async () => conversation, save: async () => undefined } as unknown as ConversationRepository,
      recordingAccess: access({ allowed }),
    });
    await handlers.get('communication.call.transcript_ready.v1')?.({
      eventId: u(),
      eventType: 'communication.call.transcript_ready.v1',
      tenantId,
      correlationId: 'c',
      occurredOnUtc: new Date().toISOString(),
      payload: { callId: call.id, transcriptFileId: u() },
    });
    return posted;
  }

  it('se publica solo si el cliente puede ver la grabación', async () => {
    expect(await postedWhen(true)).toBe(1);
    expect(await postedWhen(false)).toBe(0);
  });

  function history() {
    const conversation = chat();
    const fileId = u();
    const appended = conversation.appendSystemMessage({ body: 'Call transcript is ready', attachmentFileId: fileId });
    if (!appended.isSuccess) throw new Error('message');
    const message = appended.value;
    const conversations = {
      findById: async () => conversation,
      listMessages: async () => [message.toSnapshot()],
    } as unknown as ConversationRepository;
    return { conversation, fileId, message, conversations };
  }

  it('los que ya estaban en el chat no se descargan sin acceso', async () => {
    const h = history();
    const open = async (actorType: string, userId: string, allowed: boolean) =>
      (
        await authorizeConversationAttachment({ tenantId, userId, conversationId: h.conversation.id, fileId: h.fileId, actorType }, {
          conversations: h.conversations,
          attachmentTracking: {
            findByFileId: async () => ({ fileId: h.fileId, tenantId, conversationId: h.conversation.id, messageId: h.message.id }),
          } as never,
          messages: { findById: async () => h.message },
          ...access({ allowed }),
        })
      ).isSuccess;

    expect(await open('CustomerPortal', clientId, false)).toBe(false);
    expect(await open('CustomerPortal', clientId, true)).toBe(true);
    expect(await open('TenantEmployee', staffId, false)).toBe(true);
  });

  it('el historial y los documentos del chat no le muestran el archivo', async () => {
    const h = history();
    const deps = {
      conversations: h.conversations,
      messages: { receiptsForOwnMessages: async () => new Map() } as never,
      conversationContent: {
        listAttachments: async () => [
          { fileId: h.fileId, messageId: h.message.id, senderId: SYSTEM_SENDER_ID, category: 'Document', contentType: null, fileName: 't.txt', sizeBytes: 1, status: 'Available', createdAtUtc: new Date() },
        ],
      } as never,
    };
    const see = async (allowed: boolean) => {
      const { userPermissions } = access({ allowed });
      const effectiveSettings = { resolve: async () => ({ recording: { visibleInPortal: true }, chat: { edit: { windowMinutes: {}, maxEdits: 1 }, maxReactionsPerMessage: 1 }, media: { reactions: { catalog: [] } } }) as never };
      const base = { tenantId, conversationId: h.conversation.id, requesterUserId: clientId, requesterActorType: 'CustomerPortal' };
      const messages = await getMessages({ ...base, take: 10 }, { ...deps, userPermissions, effectiveSettings });
      const files = await listConversationContent({ ...base, tab: 'Documents' }, { ...deps, userPermissions, effectiveSettings });
      if (!messages.isSuccess || !files.isSuccess) throw new Error('read');
      return [messages.value.items[0]?.attachmentFileId, files.value.items.length];
    };

    expect(await see(true)).toEqual([h.fileId, 1]);
    expect(await see(false)).toEqual([null, 0]);
  });
});
