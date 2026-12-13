import { afterAll, describe, expect, it } from 'vitest';
import { randomUUID } from 'node:crypto';
import { PrismaClient } from '@prisma/client';
import { CustomerErasureEventTypes } from '../../src/contracts/events/customer-erasure-events.js';
import { PrismaCustomerDataEraser } from '../../src/infrastructure/persistence/prisma-customer-data-eraser.js';
import { buildCustomerErasureAck } from '../../src/application/event-handlers/customer-erasure-consumers.js';
import { PrismaTenantDataPurger } from '../../src/infrastructure/persistence/prisma-tenant-data-purger.js';
import { buildTenantPurgeAck } from '../../src/application/event-handlers/tenant-purge-consumers.js';
import { TenantPurgeEventTypes } from '../../src/contracts/events/tenant-purge-events.js';

/**
 * PB-07 con SQL Server real: una oficina de prueba (GUID nuevo) con dos clientes. Borrar uno quita su chat, sus
 * llamadas, sus reuniones propias y sus proyecciones; en lo compartido quita solo lo suyo y el otro cliente queda
 * intacto. Al final se purga la oficina de prueba completa.
 */
const prisma = new PrismaClient();
const eraser = new PrismaCustomerDataEraser(prisma);
const tenant = randomUUID();
const customer = randomUUID();
const otherCustomer = randomUUID();
const portalUser = randomUUID();
const otherPortalUser = randomUUID();
const staff = randomUUID();
const ids = {
  direct: randomUUID(),
  group: randomUUID(),
  otherDirect: randomUUID(),
  meetingChat: randomUUID(),
  call: randomUUID(),
  ownMeeting: randomUUID(),
  sharedMeeting: randomUUID(),
  clientMessage: randomUUID(),
  staffMessage: randomUUID(),
  groupClientMessage: randomUUID(),
  groupOtherMessage: randomUUID(),
  otherDirectMessage: randomUUID(),
};
const files = {
  directAttachment: randomUUID(),
  groupAttachment: randomUUID(),
  otherAttachment: randomUUID(),
  callRecording: randomUUID(),
  callTranscript: randomUUID(),
  ownMeetingRecording: randomUUID(),
  sharedMeetingRecording: randomUUID(),
};

async function conversation(id: string, kind: string, meetingId?: string): Promise<void> {
  await prisma.conversation.create({
    data: {
      Id: id,
      TenantId: tenant,
      Kind: kind,
      UniquenessKey: `${kind.toLowerCase()}:${randomUUID()}`,
      CreatedByUserId: staff,
      MeetingId: meetingId ?? null,
    },
  });
}

async function participant(conversationId: string, userId: string, customerId: string | null): Promise<void> {
  await prisma.conversationParticipant.create({
    data: {
      ConversationId: conversationId,
      TenantId: tenant,
      UserId: userId,
      DisplayName: customerId ? 'Client Name' : 'Staff Name',
      ActorType: customerId ? 'CustomerPortal' : 'TenantEmployee',
      CustomerId: customerId,
    },
  });
}

async function message(
  id: string,
  conversationId: string,
  senderId: string,
  attachmentFileId?: string,
): Promise<void> {
  await prisma.message.create({
    data: {
      Id: id,
      ConversationId: conversationId,
      TenantId: tenant,
      SenderId: senderId,
      SenderDisplayName: 'Someone',
      Kind: attachmentFileId ? 'Attachment' : 'Text',
      Body: attachmentFileId ? null : 'My SSN is on the form https://example.com',
      AttachmentFileId: attachmentFileId ?? null,
    },
  });
  if (attachmentFileId)
    await prisma.attachmentTracking.create({
      data: {
        FileId: attachmentFileId,
        MessageId: id,
        ConversationId: conversationId,
        TenantId: tenant,
        FileName: 'w2.pdf',
      },
    });
}

async function meeting(
  id: string,
  recordingFileId: string,
  people: [string, string | null][],
): Promise<void> {
  await prisma.meeting.create({
    data: {
      Id: id,
      TenantId: tenant,
      Title: 'Review with Client Name',
      Status: 'Ended',
      ShortCode: randomUUID().slice(0, 9),
      HostUserId: staff,
      CreatedByUserId: staff,
      RecordingFileId: recordingFileId,
    },
  });
  let order = 0;
  for (const [userId, customerId] of people)
    await prisma.meetingParticipant.create({
      data: {
        MeetingId: id,
        TenantId: tenant,
        UserId: userId,
        DisplayName: 'Someone',
        ActorType: customerId ? 'CustomerPortal' : 'TenantEmployee',
        CustomerId: customerId,
        Role: userId === staff ? 'Host' : 'Attendee',
        Status: 'Left',
        JoinOrder: order++,
      },
    });
  await prisma.recordingSession.create({
    data: {
      TenantId: tenant,
      Scope: 'Meeting',
      ScopeId: id,
      State: 'Ready',
      RequestedByUserId: staff,
      RequestedAtUtc: new Date(),
      RecordingFileId: recordingFileId,
    },
  });
}

async function seed(): Promise<void> {
  const now = new Date();
  await prisma.customerPortalAccount.createMany({
    data: [
      { CustomerId: customer, TenantId: tenant, UserId: portalUser },
      { CustomerId: otherCustomer, TenantId: tenant, UserId: otherPortalUser },
    ],
  });
  await prisma.customerDirectoryEntry.createMany({
    data: [
      { CustomerId: customer, TenantId: tenant, DisplayName: 'Client Name', Email: 'client@example.test' },
      {
        CustomerId: otherCustomer,
        TenantId: tenant,
        DisplayName: 'Other Client',
        Email: 'other@example.test',
      },
    ],
  });
  // Auth también avisa de las cuentas del portal: su copia lleva nombre y correo.
  await prisma.userDirectoryEntry.createMany({
    data: [
      { UserId: portalUser, TenantId: tenant, DisplayName: 'Client Name', Email: 'client@example.test' },
      { UserId: otherPortalUser, TenantId: tenant, DisplayName: 'Other Client', Email: 'other@example.test' },
      { UserId: staff, TenantId: tenant, DisplayName: 'Staff Name', Email: 'staff@example.test' },
    ],
  });
  await prisma.customerPreparerAssignment.create({
    data: { CustomerId: customer, TenantId: tenant, PreparerUserId: staff },
  });
  await prisma.customerAssignmentProjection.createMany({
    data: [
      { TenantId: tenant, CustomerId: customer, UserId: staff, Version: now },
      { TenantId: tenant, CustomerId: otherCustomer, UserId: staff, Version: now },
    ],
  });

  // Chat directo del cliente con el preparador: se borra entero.
  await conversation(ids.direct, 'Direct');
  await participant(ids.direct, staff, null);
  await participant(ids.direct, portalUser, customer);
  await message(ids.clientMessage, ids.direct, portalUser, files.directAttachment);
  await message(ids.staffMessage, ids.direct, staff);
  await prisma.messageReceipt.create({
    data: { MessageId: ids.staffMessage, UserId: portalUser, TenantId: tenant },
  });
  await prisma.messageEdit.create({
    data: {
      MessageId: ids.staffMessage,
      TenantId: tenant,
      Revision: 1,
      PreviousBody: 'old',
      EditedByUserId: staff,
      EditedAtUtc: now,
    },
  });
  await prisma.messageLink.create({
    data: {
      TenantId: tenant,
      ConversationId: ids.direct,
      MessageId: ids.staffMessage,
      Url: 'https://example.com',
      Domain: 'example.com',
      CreatedAtUtc: now,
    },
  });

  // Grupo con los dos clientes: solo sale lo del cliente borrado.
  await conversation(ids.group, 'Group');
  await participant(ids.group, staff, null);
  await participant(ids.group, portalUser, customer);
  await participant(ids.group, otherPortalUser, otherCustomer);
  await message(ids.groupClientMessage, ids.group, portalUser, files.groupAttachment);
  await message(ids.groupOtherMessage, ids.group, otherPortalUser);
  await prisma.messageReaction.create({
    data: { MessageId: ids.groupOtherMessage, TenantId: tenant, UserId: portalUser, Emoji: '👍' },
  });

  // Chat del otro cliente: intacto.
  await conversation(ids.otherDirect, 'Direct');
  await participant(ids.otherDirect, staff, null);
  await participant(ids.otherDirect, otherPortalUser, otherCustomer);
  await message(ids.otherDirectMessage, ids.otherDirect, otherPortalUser, files.otherAttachment);

  // Llamada 1:1 con grabación y transcript.
  await prisma.call.create({
    data: {
      Id: ids.call,
      TenantId: tenant,
      Kind: 'Audio',
      Status: 'Ended',
      CallerUserId: staff,
      CalleeUserId: portalUser,
      RingingAtUtc: now,
      RecordingFileId: files.callRecording,
    },
  });
  await prisma.callParticipant.create({
    data: {
      CallId: ids.call,
      TenantId: tenant,
      UserId: portalUser,
      DisplayName: 'Client Name',
      Role: 'Callee',
      JoinOrder: 1,
      CustomerId: customer,
    },
  });
  const callSession = await prisma.recordingSession.create({
    data: {
      TenantId: tenant,
      Scope: 'Call',
      ScopeId: ids.call,
      State: 'Ready',
      RequestedByUserId: staff,
      RequestedAtUtc: now,
      RecordingFileId: files.callRecording,
    },
  });
  await prisma.transcriptArtifact.create({
    data: {
      TenantId: tenant,
      Scope: 'Call',
      ScopeId: ids.call,
      RecordingSessionId: callSession.Id,
      State: 'Ready',
      TxtFileId: files.callTranscript,
    },
  });
  await prisma.meetingEventLog.create({
    data: {
      TenantId: tenant,
      Scope: 'Call',
      ScopeId: ids.call,
      Seq: 1,
      At: now,
      Type: 'joined',
      ActorUserId: portalUser,
    },
  });
  await prisma.recordingConsentEvent.create({
    data: {
      TenantId: tenant,
      Scope: 'Call',
      ScopeId: ids.call,
      UserId: portalUser,
      Response: 'Accepted',
      RespondedAtUtc: now,
    },
  });

  // Reunión solo con el cliente (más su chat e invitación por correo): se borra entera.
  await meeting(ids.ownMeeting, files.ownMeetingRecording, [
    [staff, null],
    [portalUser, customer],
  ]);
  await conversation(ids.meetingChat, 'Meeting', ids.ownMeeting);
  await participant(ids.meetingChat, portalUser, customer);
  await prisma.meetingInvitation.create({
    data: {
      MeetingId: ids.ownMeeting,
      TenantId: tenant,
      InviteeKind: 'External',
      InviteeEmail: 'client@example.test',
      TokenHash: randomUUID(),
      ExpiresAtUtc: now,
    },
  });

  // Reunión con los dos clientes: la grabación queda; sale el participante.
  await meeting(ids.sharedMeeting, files.sharedMeetingRecording, [
    [staff, null],
    [portalUser, customer],
    [otherPortalUser, otherCustomer],
  ]);

  // Avisos: la bandeja del cliente y el aviso al preparador de algo que hizo el cliente.
  for (const [userId, actor] of [
    [portalUser, null],
    [staff, portalUser],
    [staff, otherPortalUser],
  ] as const)
    await prisma.notificationEntry.create({
      data: {
        TenantId: tenant,
        UserId: userId,
        ActorUserId: actor,
        ActorDisplayName: actor ? 'Client Name' : null,
        Kind: 'chat.message',
        Title: 'New message',
        Body: 'Client Name sent a message',
        MetadataJson: '{}',
        SourceEventId: randomUUID(),
        SourceEventType: 'test',
      },
    });
}

function erase(erasureId: string) {
  return eraser.erase(tenant, customer, (result) =>
    buildCustomerErasureAck({
      tenantId: tenant,
      customerId: customer,
      erasureId,
      correlationId: 'integration-erasure',
      anonymizedRecords: result.anonymizedRecords,
      deletedRecords: result.deletedRecords,
      deletedFiles: 0,
      retained: result.retained,
      now: new Date(),
    }),
  );
}

afterAll(async () => {
  await new PrismaTenantDataPurger(prisma).purge(tenant, () =>
    buildTenantPurgeAck({
      tenantId: tenant,
      purgeRunId: randomUUID(),
      correlationId: 'integration-erasure',
      deletedRecords: 0,
      now: new Date(),
    }),
  );
  await prisma.outboxMessage.deleteMany({
    where: {
      TenantId: tenant,
      EventType: { in: [TenantPurgeEventTypes.StepCompleted, CustomerErasureEventTypes.StepCompleted] },
    },
  });
  await prisma.recordingConsentEvent.deleteMany({ where: { TenantId: tenant } });
  await prisma.$disconnect();
});

describe('CommunicationCustomerErasureTests (SQL Server)', () => {
  it('Erases_only_the_customer', async () => {
    await seed();

    const planned = (await eraser.planFiles(tenant, customer)).map((f) => f.fileId).sort();
    expect(planned).toEqual(
      [
        files.directAttachment,
        files.groupAttachment,
        files.callRecording,
        files.callTranscript,
        files.ownMeetingRecording,
      ].sort(),
    );

    const erasureId = randomUUID();
    const result = await erase(erasureId);

    expect(result.deletedRecords).toBeGreaterThan(0);
    expect([...result.retained].sort()).toEqual(['RecordingConsent', 'SharedMeetingRecording']);

    // Directorio de cuentas: solo sale la del cliente.
    const accounts = await prisma.userDirectoryEntry.findMany({ where: { TenantId: tenant } });
    expect(accounts.map((a) => a.UserId.toLowerCase()).sort()).toEqual([staff, otherPortalUser].sort());

    // Chat propio, llamada y reunión propia: fuera.
    expect(await prisma.conversation.count({ where: { Id: { in: [ids.direct, ids.meetingChat] } } })).toBe(0);
    expect(await prisma.message.count({ where: { ConversationId: ids.direct } })).toBe(0);
    expect(await prisma.attachmentTracking.count({ where: { ConversationId: ids.direct } })).toBe(0);
    expect(await prisma.call.count({ where: { Id: ids.call } })).toBe(0);
    expect(
      await prisma.recordingSession.count({ where: { ScopeId: { in: [ids.call, ids.ownMeeting] } } }),
    ).toBe(0);
    expect(await prisma.transcriptArtifact.count({ where: { ScopeId: ids.call } })).toBe(0);
    expect(await prisma.meetingEventLog.count({ where: { ScopeId: ids.call } })).toBe(0);
    expect(await prisma.meeting.count({ where: { Id: ids.ownMeeting } })).toBe(0);
    expect(await prisma.meetingInvitation.count({ where: { TenantId: tenant } })).toBe(0);

    // Grupo: queda sin lo del cliente; el otro cliente sigue.
    const groupMessages = await prisma.message.findMany({
      where: { ConversationId: ids.group },
      select: { Id: true },
    });
    expect(groupMessages.map((m) => m.Id)).toEqual([ids.groupOtherMessage]);
    expect(await prisma.messageReaction.count({ where: { MessageId: ids.groupOtherMessage } })).toBe(0);
    expect(await prisma.attachmentTracking.count({ where: { FileId: files.groupAttachment } })).toBe(0);
    const groupPeople = await prisma.conversationParticipant.findMany({
      where: { ConversationId: ids.group },
    });
    expect(groupPeople.map((p) => p.UserId).sort()).toEqual([staff, otherPortalUser].sort());

    // Reunión compartida: queda la grabación, sale el participante.
    expect(await prisma.recordingSession.count({ where: { ScopeId: ids.sharedMeeting } })).toBe(1);
    expect(
      await prisma.meetingParticipant.count({ where: { MeetingId: ids.sharedMeeting, UserId: portalUser } }),
    ).toBe(0);
    expect(await prisma.meetingParticipant.count({ where: { MeetingId: ids.sharedMeeting } })).toBe(2);

    // Proyecciones y avisos del cliente: fuera; los del otro cliente, intactos.
    expect(await prisma.customerPortalAccount.count({ where: { CustomerId: customer } })).toBe(0);
    expect(await prisma.customerDirectoryEntry.count({ where: { CustomerId: customer } })).toBe(0);
    expect(await prisma.customerPreparerAssignment.count({ where: { CustomerId: customer } })).toBe(0);
    expect(await prisma.customerAssignmentProjection.count({ where: { CustomerId: customer } })).toBe(0);
    expect(await prisma.notificationEntry.count({ where: { TenantId: tenant } })).toBe(1);
    expect(await prisma.customerPortalAccount.count({ where: { CustomerId: otherCustomer } })).toBe(1);
    expect(await prisma.customerDirectoryEntry.count({ where: { CustomerId: otherCustomer } })).toBe(1);
    expect(await prisma.message.count({ where: { ConversationId: ids.otherDirect } })).toBe(1);
    expect(await prisma.attachmentTracking.count({ where: { FileId: files.otherAttachment } })).toBe(1);

    // Consentimiento de grabación: constancia conservada.
    expect(
      await prisma.recordingConsentEvent.count({ where: { TenantId: tenant, UserId: portalUser } }),
    ).toBe(1);

    const acks = await prisma.outboxMessage.findMany({
      where: { TenantId: tenant, EventType: CustomerErasureEventTypes.StepCompleted },
    });
    expect(acks).toHaveLength(1);
    expect(JSON.parse(acks[0]?.Payload ?? '{}')).toMatchObject({
      customerId: customer,
      erasureId,
      service: 'Communication',
      deletedRecords: result.deletedRecords,
    });
  });

  it('Second_request_is_harmless', async () => {
    const result = await erase(randomUUID());

    expect(result.deletedRecords).toBe(0);
    expect(await prisma.message.count({ where: { ConversationId: ids.otherDirect } })).toBe(1);
    expect(
      await prisma.outboxMessage.count({
        where: { TenantId: tenant, EventType: CustomerErasureEventTypes.StepCompleted },
      }),
    ).toBe(2);
  });
});
