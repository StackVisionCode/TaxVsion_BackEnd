import type {
  Conversation as PrismaConversation,
  ConversationParticipant as PrismaParticipant,
  Message as PrismaMessage,
} from '@prisma/client';
import {
  Conversation,
  type ConversationSnapshot,
} from '../../domain/conversations/conversation.js';
import type { ConversationParticipantSnapshot, GroupRole } from '../../domain/conversations/conversation-participant.js';
import type { MessageSnapshot } from '../../domain/conversations/message.js';
import { openStoredTranscript } from './transcript-storage.js';
import { isConversationKind } from '../../domain/conversations/conversation-kind.js';
import { isMessageKind, isSystemMessageKind } from '../../domain/conversations/message-kind.js';
import type { MessageTranscriptState } from '../../domain/conversations/message.js';

/**
 * Mappers Prisma <-> dominio. Concentrados en un solo archivo para que
 * cualquier cambio de schema tenga un unico lugar donde tocar.
 */

export function toDomainParticipant(row: PrismaParticipant): ConversationParticipantSnapshot {
  return {
    id: row.Id,
    conversationId: row.ConversationId,
    tenantId: row.TenantId,
    userId: row.UserId,
    displayName: row.DisplayName,
    actorType: row.ActorType,
    role: toGroupRole(row.Role),
    customerId: row.CustomerId,
    isPrimaryPreparer: row.IsPrimaryPreparer,
    isMuted: row.IsMuted,
    isRemoved: row.IsRemoved,
    joinedAtUtc: row.JoinedAtUtc,
    removedAtUtc: row.RemovedAtUtc,
    lastReadAtUtc: row.LastReadAtUtc,
    lastReadMessageId: row.LastReadMessageId,
  };
}

export function toDomainMessage(row: PrismaMessage): MessageSnapshot {
  if (!isMessageKind(row.Kind)) {
    throw new Error(`Corrupted Message row: unknown Kind '${row.Kind}' (id=${row.Id})`);
  }
  return {
    id: row.Id,
    conversationId: row.ConversationId,
    tenantId: row.TenantId,
    senderId: row.SenderId,
    senderDisplayName: row.SenderDisplayName,
    kind: row.Kind,
    body: row.Body,
    attachmentFileId: row.AttachmentFileId,
    replyToMessageId: row.ReplyToMessageId,
    forwardedFromMessageId: row.ForwardedFromMessageId,
    isEdited: row.IsEdited,
    isDeleted: row.IsDeleted,
    isPinned: row.IsPinned,
    pinnedAtUtc: row.PinnedAtUtc,
    pinnedByUserId: row.PinnedByUserId,
    deletedAtUtc: row.DeletedAtUtc,
    createdAtUtc: row.CreatedAtUtc,
    editedAtUtc: row.EditedAtUtc,
    audioDurationMs: row.AudioDurationMs,
    audioWaveform: row.AudioWaveform,
    transcriptText: openStoredTranscript(row.TranscriptText),
    transcriptState: isMessageTranscriptState(row.TranscriptState) ? row.TranscriptState : null,
    transcriptLanguage: row.TranscriptLanguage,
    editCount: row.EditCount,
    systemKind: isSystemMessageKind(row.SystemKind) ? row.SystemKind : null,
  };
}

export function toDomainConversation(
  row: PrismaConversation,
  participants: PrismaParticipant[],
  recentMessages: PrismaMessage[],
): Conversation {
  if (!isConversationKind(row.Kind)) {
    throw new Error(`Corrupted Conversation row: unknown Kind '${row.Kind}' (id=${row.Id})`);
  }
  const snapshot: ConversationSnapshot = {
    id: row.Id,
    tenantId: row.TenantId,
    kind: row.Kind,
    title: row.Title,
    uniquenessKey: row.UniquenessKey,
    isArchived: row.IsArchived,
    description: row.Description,
    avatarFileId: row.AvatarFileId,
    adminsOnlyWrite: row.AdminsOnlyWrite,
    lastMessageAtUtc: row.LastMessageAtUtc,
    createdByUserId: row.CreatedByUserId,
    createdAtUtc: row.CreatedAtUtc,
    updatedAtUtc: row.UpdatedAtUtc,
    participants: participants.map(toDomainParticipant),
    recentMessages: recentMessages.map(toDomainMessage),
  };
  return Conversation.rehydrate(snapshot);
}

/** Rol persistido → dominio; cualquier valor desconocido cae a Member (el de menor privilegio). */
export function toGroupRole(value: string): GroupRole {
  return value === 'Owner' || value === 'Admin' ? value : 'Member';
}

function isMessageTranscriptState(value: string | null): value is MessageTranscriptState {
  return value === 'NotRequested' || value === 'Processing' || value === 'Ready' || value === 'Failed' || value === 'Skipped';
}
