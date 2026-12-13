/** Una conversación de la oficina con quienes participaron (también los que ya salieron). */
export interface OfficeChatConversation {
  readonly id: string;
  readonly kind: string;
  readonly title: string | null;
  readonly isArchived: boolean;
  readonly createdAtUtc: Date;
  readonly participantNames: readonly string[];
}

/** Un mensaje de la oficina, en el orden del hilo. */
export interface OfficeChatMessage {
  readonly id: string;
  readonly conversationId: string;
  readonly senderId: string;
  readonly senderDisplayName: string;
  readonly kind: string;
  readonly body: string | null;
  readonly attachmentFileId: string | null;
  readonly replyToMessageId: string | null;
  readonly isEdited: boolean;
  readonly isDeleted: boolean;
  readonly createdAtUtc: Date;
}

/** CP-08 (D-45): lectura de todo el chat de una oficina para su exportación. Solo lectura. */
export interface OfficeChatExportReader {
  countMessages(tenantId: string): Promise<number>;
  listConversations(tenantId: string): Promise<readonly OfficeChatConversation[]>;
  /** Página de mensajes en orden de conversación y fecha. */
  listMessages(tenantId: string, skip: number, take: number): Promise<readonly OfficeChatMessage[]>;
}
