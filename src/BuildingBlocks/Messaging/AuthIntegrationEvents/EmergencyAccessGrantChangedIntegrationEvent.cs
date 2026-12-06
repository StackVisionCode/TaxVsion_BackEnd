using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Una concesión de emergencia sobre una oficina se activó o terminó (DV2-05). <c>TenantId</c> es la oficina; sin
/// datos personales ni del incidente. <c>Status</c> es un código: <c>Active</c>, <c>Expired</c>, <c>Revoked</c> o
/// <c>Released</c>. Auth fija el <c>EventId</c> por concesión y estado: Notification avisa una sola vez.
/// </summary>
[MessageIdentity("auth.emergency_access_grant.changed.v1")]
public sealed record EmergencyAccessGrantChangedIntegrationEvent : IntegrationEvent
{
    public required Guid GrantId { get; init; }
    public required string Status { get; init; }
    public required string Capability { get; init; }
    public DateTime? ActivatedAtUtc { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public DateTime? EndedAtUtc { get; init; }
}
