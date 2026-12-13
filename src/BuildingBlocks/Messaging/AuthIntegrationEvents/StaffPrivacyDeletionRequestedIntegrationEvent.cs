using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// PB-08 (D-94): un miembro del equipo pidió desde su perfil que se borre su cuenta. Customer lo deja en la bandeja de
/// privacidad de su oficina, que decide (son registros laborales). Lleva el nombre y el correo al pedirlo.
/// </summary>
[MessageIdentity("auth.staff_privacy_deletion_requested.v1")]
public sealed record StaffPrivacyDeletionRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }
    public string? Details { get; init; }
    public required DateTime RequestedAtUtc { get; init; }
}
