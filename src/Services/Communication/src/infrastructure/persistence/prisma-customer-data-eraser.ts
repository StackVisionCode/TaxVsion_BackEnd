import type { Prisma, PrismaClient } from '@prisma/client';
import type { IntegrationEvent } from '../../contracts/events/integration-event.js';
import type {
  CustomerDataEraser,
  CustomerErasureResult,
} from '../../application/ports/customer-data-eraser.js';
import type { FileDeletionTarget } from '../../application/ports/file-deletion-requester.js';
import { CustomerErasureRetained } from '../../contracts/events/customer-erasure-events.js';
import { outboxRowOf } from './prisma-outbox-publisher.js';

type Db = PrismaClient | Prisma.TransactionClient;

/** Lo que es del cliente en la base de Communication. */
interface ErasureScope {
  /** Usuarios de portal del cliente (pueden ser varios si se reinvitó). */
  readonly userIds: string[];
  /** Chats solo del cliente con el equipo: se borran enteros. */
  readonly ownConversationIds: string[];
  /** Chats con otros clientes: sale solo lo del cliente. */
  readonly sharedConversationIds: string[];
  readonly callIds: string[];
  /** Reuniones sin otros clientes: se borran enteras. */
  readonly ownMeetingIds: string[];
  /** Reuniones con otros clientes: sale el participante; la grabación queda. */
  readonly sharedMeetingIds: string[];
  readonly email: string | null;
}

/** Ids por lote: SQL Server admite 2100 parámetros por consulta. */
const CHUNK = 500;
const ERASURE_TIMEOUT_MS = 10 * 60_000;

/**
 * PB-07: borra lo de un cliente en Communication, solo en su oficina. Los binarios (adjuntos, grabaciones,
 * transcripts) los borra CloudStorage a pedido (`planFiles`). Se conservan la constancia del consentimiento de
 * grabación (solo id de usuario y respuesta) y la grabación de una reunión con otros clientes.
 */
export class PrismaCustomerDataEraser implements CustomerDataEraser {
  constructor(private readonly prisma: PrismaClient) {}

  async planFiles(tenantId: string, customerId: string): Promise<readonly FileDeletionTarget[]> {
    const scope = await collectScope(this.prisma, tenantId, customerId);
    const files: FileDeletionTarget[] = [];

    const attachments = await findMany(scope.ownConversationIds, (chunk) =>
      this.prisma.message.findMany({
        where: {
          TenantId: tenantId,
          ConversationId: { in: chunk },
          AttachmentFileId: { not: null },
          ForwardedFromMessageId: null,
        },
        select: { ConversationId: true, AttachmentFileId: true, AudioDurationMs: true },
      }),
    );
    if (scope.userIds.length > 0)
      attachments.push(
        ...(await findMany(scope.sharedConversationIds, (chunk) =>
          this.prisma.message.findMany({
            where: {
              TenantId: tenantId,
              ConversationId: { in: chunk },
              SenderId: { in: scope.userIds },
              AttachmentFileId: { not: null },
              ForwardedFromMessageId: null,
            },
            select: { ConversationId: true, AttachmentFileId: true, AudioDurationMs: true },
          }),
        )),
      );
    for (const a of attachments) {
      if (!a.AttachmentFileId) continue;
      files.push({
        fileId: a.AttachmentFileId,
        ownerType: 'Communication',
        ownerId: a.ConversationId,
        folderType: a.AudioDurationMs !== null ? 'VoiceNotes' : 'Other',
      });
    }

    const scopeIds = [...scope.callIds, ...scope.ownMeetingIds];
    const sessions = await findMany(scopeIds, (chunk) =>
      this.prisma.recordingSession.findMany({
        where: { TenantId: tenantId, ScopeId: { in: chunk } },
        select: { ScopeId: true, RecordingFileId: true, TracksManifestJson: true },
      }),
    );
    for (const s of sessions) {
      if (s.RecordingFileId)
        files.push({
          fileId: s.RecordingFileId,
          ownerType: 'Communication',
          ownerId: s.ScopeId,
          folderType: 'Recordings',
        });
      for (const trackId of trackFileIds(s.TracksManifestJson))
        files.push({
          fileId: trackId,
          ownerType: 'Communication',
          ownerId: s.ScopeId,
          folderType: 'RecordingTracks',
        });
    }
    const transcripts = await findMany(scopeIds, (chunk) =>
      this.prisma.transcriptArtifact.findMany({
        where: { TenantId: tenantId, ScopeId: { in: chunk } },
        select: { ScopeId: true, TxtFileId: true, JsonFileId: true },
      }),
    );
    for (const t of transcripts)
      for (const fileId of [t.TxtFileId, t.JsonFileId])
        if (fileId)
          files.push({ fileId, ownerType: 'Communication', ownerId: t.ScopeId, folderType: 'Transcripts' });

    const unique = new Map(files.map((f) => [f.fileId, f]));
    return [...unique.values()];
  }

  async erase(
    tenantId: string,
    customerId: string,
    ack: (result: CustomerErasureResult) => IntegrationEvent,
  ): Promise<CustomerErasureResult> {
    return this.prisma.$transaction(
      async (tx) => {
        const scope = await collectScope(tx, tenantId, customerId);
        let deleted = 0;
        const retained = new Set<string>();
        const t = { TenantId: tenantId };

        // Chats propios: enteros, hijas primero.
        deleted += await eachChunk(scope.ownConversationIds, async (chunk) => {
          const inChats = { ...t, ConversationId: { in: chunk } };
          const ofChats = { ...t, Message: { ConversationId: { in: chunk } } };
          const messageIds = (await tx.message.findMany({ where: inChats, select: { Id: true } })).map(
            (m) => m.Id,
          );
          let n = await deleteVoiceNoteTranscripts(tx, tenantId, messageIds);
          n += (await tx.messageLink.deleteMany({ where: inChats })).count;
          n += (await tx.messageReceipt.deleteMany({ where: ofChats })).count;
          n += (await tx.messageReaction.deleteMany({ where: ofChats })).count;
          n += (await tx.messageEdit.deleteMany({ where: ofChats })).count;
          n += (await tx.attachmentTracking.deleteMany({ where: inChats })).count;
          n += (await tx.attachmentUploadReservation.deleteMany({ where: inChats })).count;
          n += (await tx.message.deleteMany({ where: inChats })).count;
          n += (await tx.conversationParticipant.deleteMany({ where: inChats })).count;
          n += (await tx.conversationAudit.deleteMany({ where: inChats })).count;
          n += (await tx.supportTicket.deleteMany({ where: inChats })).count;
          n += (await tx.conversation.deleteMany({ where: { ...t, Id: { in: chunk } } })).count;
          return n;
        });

        // Chats compartidos: sus mensajes, reacciones, lecturas, auditoría y su participación.
        if (scope.userIds.length > 0)
          deleted += await eachChunk(scope.sharedConversationIds, async (chunk) => {
            const own = { ...t, ConversationId: { in: chunk }, SenderId: { in: scope.userIds } };
            const messageIds = (await tx.message.findMany({ where: own, select: { Id: true } })).map(
              (m) => m.Id,
            );
            let n = await deleteVoiceNoteTranscripts(tx, tenantId, messageIds);
            n += await eachChunk(messageIds, async (ids) => {
              let m = (await tx.messageLink.deleteMany({ where: { ...t, MessageId: { in: ids } } })).count;
              m += (await tx.messageReceipt.deleteMany({ where: { ...t, MessageId: { in: ids } } })).count;
              m += (await tx.messageReaction.deleteMany({ where: { ...t, MessageId: { in: ids } } })).count;
              m += (await tx.messageEdit.deleteMany({ where: { ...t, MessageId: { in: ids } } })).count;
              m += (await tx.attachmentTracking.deleteMany({ where: { ...t, MessageId: { in: ids } } }))
                .count;
              m += (await tx.message.deleteMany({ where: { ...t, Id: { in: ids } } })).count;
              return m;
            });
            const byUser = {
              ...t,
              UserId: { in: scope.userIds },
              Message: { ConversationId: { in: chunk } },
            };
            n += (await tx.messageReaction.deleteMany({ where: byUser })).count;
            n += (await tx.messageReceipt.deleteMany({ where: byUser })).count;
            n += (
              await tx.attachmentUploadReservation.deleteMany({
                where: { ...t, ConversationId: { in: chunk }, UploadedByUserId: { in: scope.userIds } },
              })
            ).count;
            n += (
              await tx.conversationAudit.deleteMany({
                where: {
                  ...t,
                  ConversationId: { in: chunk },
                  OR: [{ ActorUserId: { in: scope.userIds } }, { TargetUserId: { in: scope.userIds } }],
                },
              })
            ).count;
            n += (
              await tx.conversationParticipant.deleteMany({
                where: {
                  ...t,
                  ConversationId: { in: chunk },
                  OR: [{ CustomerId: customerId }, { UserId: { in: scope.userIds } }],
                },
              })
            ).count;
            return n;
          });

        // Llamadas 1:1 y reuniones propias: enteras, con grabación, transcript y bitácora.
        const scopeIds = [...scope.callIds, ...scope.ownMeetingIds];
        deleted += await eachChunk(scopeIds, async (chunk) => {
          const inScope = { ...t, ScopeId: { in: chunk } };
          let n = (await tx.transcriptArtifact.deleteMany({ where: inScope })).count;
          n += (await tx.recordingSession.deleteMany({ where: inScope })).count;
          n += (await tx.meetingEventLog.deleteMany({ where: inScope })).count;
          return n;
        });
        deleted += await eachChunk(scope.callIds, async (chunk) => {
          let n = (await tx.callParticipant.deleteMany({ where: { ...t, CallId: { in: chunk } } })).count;
          n += (await tx.call.deleteMany({ where: { ...t, Id: { in: chunk } } })).count;
          return n;
        });
        deleted += await eachChunk(scope.ownMeetingIds, async (chunk) => {
          let n = (await tx.meetingParticipant.deleteMany({ where: { ...t, MeetingId: { in: chunk } } }))
            .count;
          n += (await tx.meetingInvitation.deleteMany({ where: { ...t, MeetingId: { in: chunk } } })).count;
          n += (await tx.meeting.deleteMany({ where: { ...t, Id: { in: chunk } } })).count;
          return n;
        });

        // Reuniones compartidas: sale el cliente; la grabación de todos queda.
        if (scope.userIds.length > 0)
          deleted += await eachChunk(scope.sharedMeetingIds, async (chunk) => {
            let n = (
              await tx.meetingEventLog.deleteMany({
                where: {
                  ...t,
                  ScopeId: { in: chunk },
                  OR: [{ ActorUserId: { in: scope.userIds } }, { TargetUserId: { in: scope.userIds } }],
                },
              })
            ).count;
            n += (
              await tx.meetingParticipant.deleteMany({
                where: {
                  ...t,
                  MeetingId: { in: chunk },
                  OR: [{ CustomerId: customerId }, { UserId: { in: scope.userIds } }],
                },
              })
            ).count;
            if ((await tx.recordingSession.count({ where: { ...t, ScopeId: { in: chunk } } })) > 0)
              retained.add(CustomerErasureRetained.SharedMeetingRecording);
            return n;
          });

        // Invitaciones a otras reuniones (por usuario o por el correo del cliente).
        const invitee: Prisma.MeetingInvitationWhereInput[] = [];
        if (scope.userIds.length > 0) invitee.push({ InviteeUserId: { in: scope.userIds } });
        if (scope.email) invitee.push({ InviteeEmail: scope.email });
        if (invitee.length > 0)
          deleted += (await tx.meetingInvitation.deleteMany({ where: { ...t, OR: invitee } })).count;

        // Avisos: la bandeja del cliente y los que hablan de él.
        const notices: Prisma.NotificationEntryWhereInput[] = [{ ResourceId: customerId }];
        if (scope.userIds.length > 0)
          notices.push({ UserId: { in: scope.userIds } }, { ActorUserId: { in: scope.userIds } });
        deleted += (await tx.notificationEntry.deleteMany({ where: { ...t, OR: notices } })).count;

        // Proyecciones del cliente.
        const ofCustomer = { ...t, CustomerId: customerId };
        deleted += (await tx.customerPortalAccount.deleteMany({ where: ofCustomer })).count;
        deleted += (await tx.customerDirectoryEntry.deleteMany({ where: ofCustomer })).count;
        // La cuenta del portal también está en el directorio de usuarios, con nombre y correo.
        if (scope.userIds.length > 0)
          deleted += (
            await tx.userDirectoryEntry.deleteMany({ where: { ...t, UserId: { in: scope.userIds } } })
          ).count;
        deleted += (await tx.customerPreparerAssignment.deleteMany({ where: ofCustomer })).count;
        deleted += (await tx.customerAssignmentProjection.deleteMany({ where: ofCustomer })).count;

        if (
          scope.userIds.length > 0 &&
          (await tx.recordingConsentEvent.count({ where: { ...t, UserId: { in: scope.userIds } } })) > 0
        )
          retained.add(CustomerErasureRetained.RecordingConsent);

        const result: CustomerErasureResult = {
          anonymizedRecords: 0,
          deletedRecords: deleted,
          retained: [...retained],
        };
        // Guardar antes de publicar: el acuse sale por el outbox con el borrado.
        await tx.outboxMessage.create({ data: outboxRowOf(ack(result)) });
        return result;
      },
      { timeout: ERASURE_TIMEOUT_MS, maxWait: 10_000 },
    );
  }
}

async function collectScope(db: Db, tenantId: string, customerId: string): Promise<ErasureScope> {
  const t = { TenantId: tenantId };
  const directory = await db.customerDirectoryEntry.findFirst({
    where: { ...t, CustomerId: customerId },
    select: { Email: true },
  });
  const users = new Set<string>();
  const add = (rows: { UserId: string }[]) => rows.forEach((r) => users.add(r.UserId.toLowerCase()));
  add(
    await db.customerPortalAccount.findMany({
      where: { ...t, CustomerId: customerId },
      select: { UserId: true },
    }),
  );
  add(
    await db.conversationParticipant.findMany({
      where: { ...t, CustomerId: customerId },
      select: { UserId: true },
    }),
  );
  add(
    await db.callParticipant.findMany({ where: { ...t, CustomerId: customerId }, select: { UserId: true } }),
  );
  add(
    await db.meetingParticipant.findMany({
      where: { ...t, CustomerId: customerId },
      select: { UserId: true },
    }),
  );
  const userIds = [...users];
  const mine: Prisma.ConversationParticipantWhereInput =
    userIds.length > 0
      ? { OR: [{ CustomerId: customerId }, { UserId: { in: userIds } }] }
      : { CustomerId: customerId };

  // Reuniones: propias si ningún otro cliente participó.
  const meetingIds = unique(
    (
      await db.meetingParticipant.findMany({
        where: { ...t, ...(mine as Prisma.MeetingParticipantWhereInput) },
        select: { MeetingId: true },
      })
    ).map((p) => p.MeetingId),
  );
  const sharedMeetings = new Set(
    (
      await findMany(meetingIds, (chunk) =>
        db.meetingParticipant.findMany({
          where: {
            ...t,
            MeetingId: { in: chunk },
            CustomerId: { not: null },
            NOT: { CustomerId: customerId },
          },
          select: { MeetingId: true },
        }),
      )
    ).map((p) => p.MeetingId),
  );
  const ownMeetingIds = meetingIds.filter((id) => !sharedMeetings.has(id));

  // Chats: propios si son directos o de soporte sin otros clientes, o el chat de una reunión propia.
  const conversationIds = unique(
    (
      await db.conversationParticipant.findMany({
        where: { ...t, ...mine },
        select: { ConversationId: true },
      })
    ).map((p) => p.ConversationId),
  );
  const conversations = await findMany(conversationIds, (chunk) =>
    db.conversation.findMany({
      where: { ...t, Id: { in: chunk } },
      select: { Id: true, Kind: true, MeetingId: true },
    }),
  );
  const withOtherCustomers = new Set(
    (
      await findMany(conversationIds, (chunk) =>
        db.conversationParticipant.findMany({
          where: {
            ...t,
            ConversationId: { in: chunk },
            CustomerId: { not: null },
            NOT: { CustomerId: customerId },
          },
          select: { ConversationId: true },
        }),
      )
    ).map((p) => p.ConversationId),
  );
  const ownMeetings = new Set(ownMeetingIds);
  const ownConversationIds: string[] = [];
  const sharedConversationIds: string[] = [];
  for (const c of conversations) {
    const own =
      (c.MeetingId !== null && ownMeetings.has(c.MeetingId)) ||
      ((c.Kind === 'Direct' || c.Kind === 'Support') && !withOtherCustomers.has(c.Id));
    (own ? ownConversationIds : sharedConversationIds).push(c.Id);
  }
  // Chat de una reunión propia en el que el cliente no escribió.
  const meetingChats = await findMany(ownMeetingIds, (chunk) =>
    db.conversation.findMany({ where: { ...t, MeetingId: { in: chunk } }, select: { Id: true } }),
  );
  for (const c of meetingChats) if (!ownConversationIds.includes(c.Id)) ownConversationIds.push(c.Id);

  const callIds = unique(
    (
      await db.callParticipant.findMany({
        where: { ...t, ...(mine as Prisma.CallParticipantWhereInput) },
        select: { CallId: true },
      })
    ).map((p) => p.CallId),
  );

  return {
    userIds,
    ownConversationIds,
    sharedConversationIds: sharedConversationIds.filter((id) => !ownConversationIds.includes(id)),
    callIds,
    ownMeetingIds,
    sharedMeetingIds: meetingIds.filter((id) => sharedMeetings.has(id)),
    email: directory?.Email ?? null,
  };
}

/** Transcripts de notas de voz de los mensajes que se borran (el texto va en el mensaje). */
async function deleteVoiceNoteTranscripts(
  tx: Prisma.TransactionClient,
  tenantId: string,
  messageIds: string[],
): Promise<number> {
  return eachChunk(
    messageIds,
    async (ids) =>
      (
        await tx.transcriptArtifact.deleteMany({
          where: { TenantId: tenantId, Scope: 'VoiceNote', ScopeId: { in: ids } },
        })
      ).count,
  );
}

function trackFileIds(manifestJson: string | null): string[] {
  if (!manifestJson) return [];
  try {
    const manifest = JSON.parse(manifestJson) as { audioTracks?: { fileId?: unknown }[] };
    return (manifest.audioTracks ?? [])
      .map((t) => t.fileId)
      .filter((id): id is string => typeof id === 'string');
  } catch {
    return [];
  }
}

function unique(values: string[]): string[] {
  return [...new Set(values)];
}

async function eachChunk(
  ids: readonly string[],
  work: (chunk: string[]) => Promise<number>,
): Promise<number> {
  let total = 0;
  for (let i = 0; i < ids.length; i += CHUNK) total += await work(ids.slice(i, i + CHUNK));
  return total;
}

async function findMany<T>(ids: readonly string[], query: (chunk: string[]) => Promise<T[]>): Promise<T[]> {
  const rows: T[] = [];
  for (let i = 0; i < ids.length; i += CHUNK) rows.push(...(await query(ids.slice(i, i + CHUNK))));
  return rows;
}
