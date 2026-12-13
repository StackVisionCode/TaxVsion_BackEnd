import type { Message, MessageSnapshot } from '../../domain/conversations/message.js';
import type { MessageReaction, MessageReactionSnapshot } from '../../domain/conversations/message-reaction.js';

/**
 * Operaciones que mutan un mensaje SIN cargar el aggregate completo
 * (edit / delete / mark-batch-read). Cada operacion valida tenant y ownership
 * antes de aplicar. Cierra el N+1 legacy (mark_messages_read por lote).
 */
/** F8: una versión anterior de un mensaje editado (Revision 1 = el texto original). */
export interface MessageEditRecord {
  readonly revision: number;
  readonly previousBody: string;
  readonly editedByUserId: string;
  readonly editedAtUtc: Date;
}

export interface MessageRepository {
  findById(tenantId: string, messageId: string): Promise<Message | null>;

  update(tenantId: string, message: Message): Promise<void>;
  /** F8: guarda la edición (texto, contador) y la versión anterior en una sola transacción. */
  recordEdit(tenantId: string, message: Message, edit: MessageEditRecord): Promise<void>;
  /** F8: versiones anteriores, de la más vieja a la más nueva. */
  listEdits(tenantId: string, messageId: string): Promise<MessageEditRecord[]>;
  /** F8a (D-15): adjuntos que ya mandó el usuario en esta conversación (incluye borrados: el tope no se esquiva borrando). */
  countAttachmentsBySender(tenantId: string, conversationId: string, senderId: string): Promise<number>;
  /** F2-06 (PB-01): mensajes no borrados que siguen usando el archivo (p. ej. reenvíos). */
  countActiveByAttachment?(tenantId: string, fileId: string): Promise<number>;
  /** Último reenvío vivo de ese archivo en la conversación: es lo que deja abrirlo en el chat destino. */
  findForwardWithAttachment?(tenantId: string, conversationId: string, fileId: string): Promise<Message | null>;
  /** F2-06 (PB-01): borrar "for everyone" se lleva también los textos anteriores. */
  deleteEdits?(tenantId: string, messageId: string): Promise<void>;

  /**
   * Fase Backend 9 — persiste un mensaje reenviado (mismo shape que un send
   * normal pero via message-repo directo, ya que el forward no rehidrata el
   * Conversation destino completo — solo aplica ensureActiveParticipant al
   * caller). Devuelve void; el use case propaga el snapshot ya en memoria.
   */
  insertForwarded(tenantId: string, message: Message): Promise<void>;

  /**
   * Marca receipts de lectura para todos los mensajes de una conversacion
   * hasta `lastReadMessageId`. Idempotente: si el receipt ya existe con
   * `ReadAtUtc`, no se sobrescribe.
   */
  markBatchRead(input: {
    tenantId: string;
    conversationId: string;
    userId: string;
    lastReadMessageId: string;
    now: Date;
  }): Promise<{ markedCount: number }>;

  /**
   * Registra que el usuario recibio el mensaje (Delivered). Insert-or-ignore
   * a nivel BD para evitar N+1 upserts como el legacy.
   */
  recordDelivered(input: {
    tenantId: string;
    conversationId: string;
    messageIds: readonly string[];
    userId: string;
    now: Date;
  }): Promise<void>;

  /**
   * Marca ENTREGA (Delivered) para todos los mensajes de la conversación hasta
   * `upToMessageId` cuyo emisor NO es `userId`. Espeja `markBatchRead` pero sin
   * tocar `ReadAtUtc` (entregado ≠ leído). Idempotente (WHERE DeliveredAtUtc IS NULL).
   */
  markBatchDelivered(input: {
    tenantId: string;
    conversationId: string;
    userId: string;
    upToMessageId: string;
    now: Date;
  }): Promise<{ markedCount: number }>;

  /**
   * Marca ENTREGA (Delivered) del BACKLOG entrante al CONECTAR: recorre las conversaciones dadas y
   * marca delivered todo mensaje cuyo emisor NO es `userId`, no borrado, y sin receipt previo. Es lo
   * que hace cumplir "conectado = entregado (2 grises)" para mensajes que llegaron ANTES de que el
   * socket estuviera vivo (el camino en vivo `markBatchDelivered` solo cubre lo que llega por evento).
   * Devuelve, por conversación con marcas nuevas, el último mensaje entregado (para el receipt) y el
   * conteo — así el handler emite `chat.message.delivered` solo a las salas que cambiaron.
   */
  markPendingDeliveredForConversations(input: {
    tenantId: string;
    userId: string;
    conversationIds: readonly string[];
    now: Date;
  }): Promise<{ conversationId: string; upToMessageId: string; markedCount: number }[]>;

  /**
   * Para pintar cotejos al cargar historial: dado un set de mensajes PROPIOS del
   * emisor, devuelve el estado agregado del/los OTRO(S) participante(s):
   * `deliveredAtUtc` = el más reciente entregado (null si ningún otro lo recibió),
   * `readAtUtc` = el más reciente leído (null si ningún otro lo leyó). En 1:1 es el
   * receipt del único otro; suficiente para el caso cliente↔preparador.
   */
  receiptsForOwnMessages(input: {
    tenantId: string;
    ownerUserId: string;
    messageIds: readonly string[];
  }): Promise<Map<string, { deliveredAtUtc: Date | null; readAtUtc: Date | null }>>;

  listByIds(tenantId: string, ids: readonly string[]): Promise<MessageSnapshot[]>;

  /**
   * Fase Backend 9 — reactions. Insert-or-noop sobre el unique
   * (MessageId, UserId, Emoji) — un usuario que "reacciona" con el mismo
   * emoji dos veces no genera dos filas. Devuelve `wasNew: false` en ese
   * caso para que el use case no re-emita el socket event.
   */
  addReaction(reaction: MessageReaction): Promise<{ wasNew: boolean }>;

  /** Elimina la fila exacta (MessageId, UserId, Emoji). Idempotente. */
  removeReaction(input: {
    tenantId: string;
    messageId: string;
    userId: string;
    emoji: string;
  }): Promise<{ wasPresent: boolean }>;

  listReactionsByMessage(tenantId: string, messageId: string): Promise<MessageReactionSnapshot[]>;
  /** F8d (T-26): reacciones de varios mensajes (historial). Opcional para no tocar los fakes viejos. */
  listReactionsByMessages?(tenantId: string, messageIds: readonly string[]): Promise<MessageReactionSnapshot[]>;

  /**
   * Fase Backend 9 — full-text search por LIKE (SQL Server sin Full-Text
   * catalog en el entorno actual). Filtrado siempre por tenant + conversation
   * + isDeleted=false. Devuelve solo mensajes visibles al llamador; la
   * verificacion de participacion la hace el use case ANTES de llamar aca.
   * Case-insensitive (usa el collation del DB, tipicamente CI_AI).
   */
  searchByBody(input: {
    tenantId: string;
    conversationId: string;
    query: string;
    limit: number;
    /** F8b (D-21). */
    notBeforeUtc?: Date | null;
  }): Promise<MessageSnapshot[]>;
}
