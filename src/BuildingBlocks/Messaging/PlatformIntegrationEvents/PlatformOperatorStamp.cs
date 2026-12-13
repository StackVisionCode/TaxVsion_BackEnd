namespace BuildingBlocks.Messaging.PlatformIntegrationEvents;

/// <summary>
/// Quién actúa desde la consola de plataforma (V2-F2-L04). Lo arma la Api y viaja en el comando; un comando sin
/// sello (pedido de una oficina) no se audita. Así la capa Application no toca HTTP.
/// F1-10 (PC-03): <see cref="TicketId"/> sale de la cabecera del ticket; <see cref="TicketRequired"/>, de la opción.
/// </summary>
public sealed record PlatformOperatorStamp(
    Guid OperatorUserId,
    string? RemoteIp,
    string CorrelationId,
    string? TicketId = null,
    bool TicketRequired = false
);
