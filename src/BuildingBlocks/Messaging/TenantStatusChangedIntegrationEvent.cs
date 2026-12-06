using Wolverine.Attributes;

namespace BuildingBlocks.Messaging;

[MessageIdentity("BuildingBlocks.Messaging.TenantStatusChangedIntegrationEvent")]
public sealed record TenantStatusChangedIntegrationEvent : IntegrationEvent
{
    public required Guid ChangedTenantId { get; init; }
    public required string Status { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>Versión de la oficina al emitirlo. Null en mensajes viejos: se aplican como siempre.</summary>
    public long? TenantVersion { get; init; }

    /// <summary>Código del motivo (V2-F5-L01), p. ej. <c>non_payment</c>. Opcional y aditivo; nunca el texto libre.</summary>
    public string? ReasonCode { get; init; }

    /// <summary>
    /// Fin de la ventana de exportación de una oficina cerrada (V2-F5-L09). Opcional y aditivo: null si no está cerrada
    /// o se cerró antes del calendario de retención. Auth lo copia a su registro de oficinas (V2-F5-L12).
    /// </summary>
    public DateTime? ExportWindowEndsAtUtc { get; init; }
}
