using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// SP-37: Auth registró una alerta de seguridad de la plataforma (muchos inicios fallidos, muchos accesos denegados,
/// un rol de administrador o dueño concedido, una acción de soporte). Notification avisa a los operadores. Solo
/// metadatos: la IP va enmascarada.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record PlatformSecurityAlertRaisedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "auth.platform_security_alert_raised.v1";

    public required Guid AlertId { get; init; }

    /// <summary>Uno de los tipos de Auth (<c>failed_logins_by_account</c>, <c>owner_changed</c>…).</summary>
    public required string Kind { get; init; }

    public Guid? SubjectTenantId { get; init; }
    public Guid? SubjectUserId { get; init; }
    public string? MaskedIp { get; init; }
    public required int Count { get; init; }
    public required int WindowMinutes { get; init; }
    public string? Detail { get; init; }
    public required DateTime DetectedAtUtc { get; init; }
}
