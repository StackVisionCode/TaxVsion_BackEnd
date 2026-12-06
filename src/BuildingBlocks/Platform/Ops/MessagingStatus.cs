namespace BuildingBlocks.Platform.Ops;

/// <summary>
/// V2-F8-L01: estado de la mensajería de Wolverine de un servicio (outbox, inbox y cola de errores). Solo tipo,
/// conteo y antigüedad: nunca el cuerpo del mensaje ni el texto de la excepción.
/// </summary>
public sealed record MessagingStatusResponse(
    string Service,
    DateTimeOffset CapturedAtUtc,
    MessageQueueStatus Outbox,
    MessageQueueStatus Inbox,
    int ScheduledCount,
    MessageQueueStatus DeadLetters,
    IReadOnlyList<DeadLetterTypeCount> DeadLetterTypes,
    IReadOnlyList<DeadLetterEntry> RecentDeadLetters
);

/// <summary>Conteo y antigüedad del más viejo en segundos (null si no hay o Wolverine no guarda la hora).</summary>
public sealed record MessageQueueStatus(int Count, long? OldestAgeSeconds);

/// <summary>Mensajes en la cola de errores agrupados por tipo de mensaje y tipo de excepción.</summary>
public sealed record DeadLetterTypeCount(
    string MessageType,
    string? ExceptionType,
    int Count,
    DateTimeOffset? OldestSentAtUtc
);

/// <summary>Un mensaje de la cola de errores, para reintentarlo o descartarlo por id.</summary>
public sealed record DeadLetterEntry(
    Guid Id,
    string MessageType,
    string? ExceptionType,
    DateTimeOffset? SentAtUtc,
    bool Replayable
);

/// <summary>Lo que manda el Gateway al servicio para reintentar o descartar: el motivo y quién lo pide.</summary>
public sealed record DeadLetterActionRequest(
    string Reason,
    Guid OperatorUserId,
    string? OperatorIp = null,
    string? CorrelationId = null
);

/// <summary>Resultado de reintentar o descartar.</summary>
public sealed record DeadLetterActionResponse(Guid Id, string Action, string MessageType);

/// <summary>Rutas internas de la pieza (solo token de servicio).</summary>
public static class PlatformOpsRoutes
{
    public const string Messaging = "internal/ops/messaging";

    public static string DeadLetterAction(Guid id, string action) => $"{Messaging}/dead-letters/{id:D}/{action}";

    public const string Replay = "replay";

    public const string Discard = "discard";
}

/// <summary>Códigos de auditoría del operador para la cola de errores.</summary>
public static class PlatformOpsAuditActions
{
    public const string DeadLetterReplay = "platform.messaging.dead_letter.replay";

    public const string DeadLetterDiscard = "platform.messaging.dead_letter.discard";

    public const string DeadLetterResource = "DeadLetterMessage";
}
