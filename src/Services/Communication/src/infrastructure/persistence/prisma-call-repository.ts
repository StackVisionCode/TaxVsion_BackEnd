import type { Prisma, PrismaClient } from '@prisma/client';
import type { Call, CallSnapshot } from '../../domain/calls/call.js';
import type { CallHistoryFilter, CallRepository } from '../../application/ports/call-repository.js';
import { toDomainCall, toDomainCallParticipant } from './call-mapper.js';

export class PrismaCallRepository implements CallRepository {
  constructor(private readonly prisma: PrismaClient) {}

  async save(call: Call): Promise<void> {
    const snapshot = call.toSnapshot();
    await this.prisma.$transaction(async (tx) => {
      await tx.call.upsert({
        where: { Id: snapshot.id },
        create: {
          Id: snapshot.id,
          TenantId: snapshot.tenantId,
          Kind: snapshot.kind,
          Status: snapshot.status,
          CallerUserId: snapshot.callerUserId,
          CalleeUserId: snapshot.calleeUserId,
          ConversationId: snapshot.conversationId,
          RingingAtUtc: snapshot.ringingAtUtc,
          AcceptedAtUtc: snapshot.acceptedAtUtc,
          StartedAtUtc: snapshot.startedAtUtc,
          EndedAtUtc: snapshot.endedAtUtc,
          EndReason: snapshot.endReason,
          DurationSeconds: snapshot.durationSeconds,
          RecordingRequested: snapshot.recordingRequested,
          RecordingFileId: snapshot.recordingFileId,
          TranscriptFileId: snapshot.transcriptFileId,
          MaxDurationMinutes: snapshot.maxDurationMinutes,
          EndsAtUtc: snapshot.endsAtUtc,
          LastDurationWarningSeconds: snapshot.lastDurationWarningSeconds,
          VideoStartedAtUtc: snapshot.videoStartedAtUtc ?? null,
          CreatedAtUtc: snapshot.createdAtUtc,
          UpdatedAtUtc: snapshot.updatedAtUtc,
        },
        update: {
          // El tipo cambia al pasar de audio a video.
          Kind: snapshot.kind,
          Status: snapshot.status,
          AcceptedAtUtc: snapshot.acceptedAtUtc,
          StartedAtUtc: snapshot.startedAtUtc,
          EndedAtUtc: snapshot.endedAtUtc,
          EndReason: snapshot.endReason,
          DurationSeconds: snapshot.durationSeconds,
          RecordingFileId: snapshot.recordingFileId,
          TranscriptFileId: snapshot.transcriptFileId,
          MaxDurationMinutes: snapshot.maxDurationMinutes,
          EndsAtUtc: snapshot.endsAtUtc,
          LastDurationWarningSeconds: snapshot.lastDurationWarningSeconds,
          VideoStartedAtUtc: snapshot.videoStartedAtUtc ?? null,
          UpdatedAtUtc: snapshot.updatedAtUtc,
        },
      });

      for (const p of snapshot.participants) {
        await tx.callParticipant.upsert({
          where: { CallId_UserId: { CallId: snapshot.id, UserId: p.userId } },
          create: {
            Id: p.id,
            CallId: snapshot.id,
            TenantId: p.tenantId,
            UserId: p.userId,
            DisplayName: p.displayName,
            Role: p.role,
            JoinOrder: p.joinOrder,
            JoinedAtUtc: p.joinedAtUtc,
            LeftAtUtc: p.leftAtUtc,
            AudioEnabled: p.audioEnabled,
            VideoEnabled: p.videoEnabled,
            ScreenSharing: p.screenSharing,
            ScreenShareStartedAtUtc: p.screenShareStartedAtUtc,
            ConnectionQuality: p.connectionQuality,
            CustomerId: p.customerId,
          },
          update: {
            DisplayName: p.displayName,
            LeftAtUtc: p.leftAtUtc,
            AudioEnabled: p.audioEnabled,
            VideoEnabled: p.videoEnabled,
            ScreenSharing: p.screenSharing,
            ScreenShareStartedAtUtc: p.screenShareStartedAtUtc,
            ConnectionQuality: p.connectionQuality,
          },
        });
      }
    });
  }

  async findById(tenantId: string, callId: string): Promise<Call | null> {
    const row = await this.prisma.call.findFirst({ where: { Id: callId, TenantId: tenantId } });
    if (!row) return null;
    const participants = await this.prisma.callParticipant.findMany({
      where: { CallId: callId, TenantId: tenantId },
    });
    return toDomainCall(row, participants);
  }

  async findRingingOlderThan(cutoffUtc: Date): Promise<CallSnapshot[]> {
    const rows = await this.prisma.call.findMany({
      where: { Status: 'Ringing', RingingAtUtc: { lt: cutoffUtc } },
      include: { Participants: true },
    });
    return rows.map((row) => ({
      id: row.Id,
      tenantId: row.TenantId,
      kind: row.Kind === 'Video' ? 'Video' : 'Audio',
      status: 'Ringing',
      callerUserId: row.CallerUserId,
      calleeUserId: row.CalleeUserId,
      conversationId: row.ConversationId,
      ringingAtUtc: row.RingingAtUtc,
      acceptedAtUtc: row.AcceptedAtUtc,
      startedAtUtc: row.StartedAtUtc,
      endedAtUtc: row.EndedAtUtc,
      endReason: null,
      durationSeconds: row.DurationSeconds,
      recordingRequested: row.RecordingRequested,
      recordingFileId: row.RecordingFileId,
      transcriptFileId: row.TranscriptFileId,
      maxDurationMinutes: row.MaxDurationMinutes,
      endsAtUtc: row.EndsAtUtc,
      lastDurationWarningSeconds: row.LastDurationWarningSeconds,
      videoStartedAtUtc: row.VideoStartedAtUtc,
      createdAtUtc: row.CreatedAtUtc,
      updatedAtUtc: row.UpdatedAtUtc,
      participants: row.Participants.map(toDomainCallParticipant),
    }));
  }

  async listRecentForUser(input: {
    tenantId: string;
    userId: string;
    take: number;
    skip: number;
    filter?: CallHistoryFilter;
  }): Promise<CallSnapshot[]> {
    const rows = await this.prisma.call.findMany({
      where: userHistoryWhere(input.tenantId, input.userId, input.filter),
      include: { Participants: true },
      orderBy: { RingingAtUtc: 'desc' },
      take: input.take,
      skip: input.skip,
    });
    return rows.map((row) => toDomainCall(row, row.Participants).toSnapshot());
  }

  /** F4: llamadas en curso con tope que vence antes de `cutoffUtc` (cross-tenant: el scheduler barre todas). */
  async listEndingBefore(cutoffUtc: Date): Promise<Call[]> {
    const rows = await this.prisma.call.findMany({
      where: { Status: { in: ['Accepted', 'Active'] }, EndsAtUtc: { not: null, lte: cutoffUtc } },
      include: { Participants: true },
      take: 500,
    });
    return rows.map((row) => toDomainCall(row, row.Participants));
  }

  async listOpenAcceptedBefore(cutoffUtc: Date, take: number): Promise<Call[]> {
    const rows = await this.prisma.call.findMany({
      where: { Status: { in: ['Accepted', 'Active'] }, AcceptedAtUtc: { not: null, lte: cutoffUtc } },
      include: { Participants: true },
      orderBy: { AcceptedAtUtc: 'asc' },
      take,
    });
    return rows.map((row) => toDomainCall(row, row.Participants));
  }

  /** F4: llamadas abiertas (sonando o en curso) de una oficina, para `maxConcurrentCalls`. */
  async countOpenForTenant(tenantId: string): Promise<number> {
    return this.prisma.call.count({ where: { TenantId: tenantId, Status: { in: ['Ringing', 'Accepted', 'Active'] } } });
  }

  /** D-58: llamadas en las que participo el cliente (columna CustomerId), sin pasar por su cuenta de portal. */
  async listRecentForCustomer(input: { tenantId: string; customerId: string; take: number; skip: number }): Promise<CallSnapshot[]> {
    const rows = await this.prisma.call.findMany({
      where: { TenantId: input.tenantId, Participants: { some: { CustomerId: input.customerId } } },
      include: { Participants: true },
      orderBy: { RingingAtUtc: 'desc' },
      take: input.take,
      skip: input.skip,
    });
    return rows.map((row) => toDomainCall(row, row.Participants).toSnapshot());
  }

  async countRecentForUser(tenantId: string, userId: string, filter?: CallHistoryFilter): Promise<number> {
    return this.prisma.call.count({ where: userHistoryWhere(tenantId, userId, filter) });
  }
}

/**
 * Llamadas del usuario con los filtros de la pagina Calls (cliente = algun participante con CustomerId).
 * Van en AND porque audiencia y busqueda filtran ambas por participantes.
 */
function userHistoryWhere(tenantId: string, userId: string, filter?: CallHistoryFilter): Prisma.CallWhereInput {
  const clientParticipant = { CustomerId: { not: null } };
  const and: Prisma.CallWhereInput[] = [];
  if (filter?.audience === 'client') and.push({ Participants: { some: clientParticipant } });
  if (filter?.audience === 'team') and.push({ Participants: { none: clientParticipant } });
  if (filter?.recordedOnly) and.push({ RecordingFileId: { not: null } });
  // El nombre se busca en el OTRO participante (SQL Server compara sin mayusculas por la intercalacion).
  if (filter?.search) and.push({ Participants: { some: { UserId: { not: userId }, DisplayName: { contains: filter.search } } } });
  return {
    TenantId: tenantId,
    OR: [{ CallerUserId: userId }, { CalleeUserId: userId }],
    ...(and.length > 0 ? { AND: and } : {}),
  };
}
