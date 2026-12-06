using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Se pidió avisar a una oficina afectada por un incidente de seguridad (DV2-22): Notification manda el correo a sus
/// administradores. <c>TenantId</c> es la oficina afectada; solo lleva los datos de esa oficina, sin nombres ni texto
/// libre. <c>Severity</c> y <c>DataEncryption</c> son códigos (<c>High</c>, <c>NotEncrypted</c>…). Auth fija el
/// <c>EventId</c> por incidente y oficina.
/// </summary>
[MessageIdentity("auth.security_incident.office_notice_requested.v1")]
public sealed record SecurityIncidentOfficeNoticeRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid IncidentId { get; init; }
    public required DateTime DiscoveredAtUtc { get; init; }
    public required string Severity { get; init; }
    public required int AffectedCount { get; init; }
    public required string DataEncryption { get; init; }
}
