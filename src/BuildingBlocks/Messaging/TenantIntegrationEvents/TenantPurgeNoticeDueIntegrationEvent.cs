using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// V2-F5-L09: aviso previo a la purga de una oficina cerrada. Lo publica el job diario de Tenant, una vez por etapa
/// (30 días antes y el día de la purga), solo con <c>Tenant:Purge:Enabled</c>. Notification avisa al dueño.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record TenantPurgeNoticeDueIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "tenant.purge_notice_due.v1";

    public required Guid OfficeTenantId { get; init; }

    /// <summary><see cref="TenantPurgeNoticeStages"/>.</summary>
    public required string Stage { get; init; }

    public required DateTime ClosedAtUtc { get; init; }
    public required DateTime ExportWindowEndsAtUtc { get; init; }
    public required DateTime PurgeScheduledAtUtc { get; init; }

    /// <summary>
    /// CP-11: correo de contacto de la oficina (su perfil), para cuando no queda dueño ni administrador activo que
    /// reciba el aviso. Opcional: los mensajes viejos no lo traen.
    /// </summary>
    public string? FallbackEmail { get; init; }
}

public static class TenantPurgeNoticeStages
{
    /// <summary>Faltan 30 días o menos.</summary>
    public const string Upcoming = "Upcoming";

    /// <summary>Hoy es el día de la purga.</summary>
    public const string PurgeDay = "PurgeDay";
}
