using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PlatformIntegrationEvents;

/// <summary>
/// Un operador de plataforma hizo (o intentó) una acción. Lo publica el servicio dueño de la acción con
/// <see cref="PlatformOperatorAudit"/>; Auth lo guarda en su almacén de solo escritura. <c>TenantId</c> del sobre
/// = tenant Platform; la oficina afectada va en <see cref="TargetTenantId"/>. Nunca lleva contenido de oficinas.
/// </summary>
[MessageIdentity("platform.operator_action.recorded.v1")]
public sealed record PlatformOperatorActionRecordedIntegrationEvent : IntegrationEvent
{
    public required Guid OperatorUserId { get; init; }

    /// <summary>Código estable <c>area.recurso.verbo</c>.</summary>
    public required string Action { get; init; }

    public required string ResourceType { get; init; }

    public required string ResourceId { get; init; }

    public Guid? TargetTenantId { get; init; }

    /// <summary><see cref="PlatformOperatorActionOutcomes"/>.</summary>
    public required string Outcome { get; init; }

    public string? Reason { get; init; }

    public string? TicketId { get; init; }

    public string? BeforeJson { get; init; }

    public string? AfterJson { get; init; }

    /// <summary>Lectura de datos sensibles (no cambia nada, pero queda registrada).</summary>
    public bool IsSensitiveRead { get; init; }

    /// <summary>IP del operador recortada a /24 (IPv4) o /48 (IPv6).</summary>
    public string? IpMasked { get; init; }

    public required string SourceService { get; init; }
}

public static class PlatformOperatorActionOutcomes
{
    public const string Succeeded = "Succeeded";
    public const string Denied = "Denied";
}
