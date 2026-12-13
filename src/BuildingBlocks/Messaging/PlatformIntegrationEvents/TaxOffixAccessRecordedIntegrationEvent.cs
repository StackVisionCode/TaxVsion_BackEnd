using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PlatformIntegrationEvents;

/// <summary>
/// F1-10 (PC-03): un operador de TaxOffix actuó sobre la oficina (escritura o lectura sensible). Lo publica Auth al
/// guardar la acción; <c>TenantId</c> es la oficina. Sin notas, IP ni identidad del operador (D-21).
/// </summary>
[MessageIdentity("platform.taxoffix_access.recorded.v1")]
public sealed record TaxOffixAccessRecordedIntegrationEvent : IntegrationEvent
{
    /// <summary>Fila de la auditoría de operadores (Auth) que originó el aviso.</summary>
    public required Guid AuditEntryId { get; init; }

    /// <summary>Código estable <c>area.recurso.verbo</c>.</summary>
    public required string Action { get; init; }

    public required string SourceService { get; init; }

    public bool IsSensitiveRead { get; init; }

    public string? TicketId { get; init; }
}
