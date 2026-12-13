using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Publicado por Auth al crear o reenviar un EmailVerificationChallenge de signup pago-primero
/// (PayFlow_Implementation_Plan.md §Fase 5). TenantId queda en Guid.Empty — el proceso es
/// pre-tenant, igual que SaaSPaymentType.OnboardingInitial (plan §3.3).
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.AuthIntegrationEvents.OnboardingOtpRequestedIntegrationEvent")]
public sealed record OnboardingOtpRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid ChallengeId { get; init; }
    public required string Email { get; init; }

    /// <summary>SP-28: el código en claro solo viaja si Auth no pudo cifrarlo (mensajes viejos lo traen siempre).</summary>
    public string? OtpCode { get; init; }

    /// <summary>SP-28: el código cifrado (<see cref="AuthTokenPayloadSchemas.OnboardingOtp"/>). Notification lo prefiere.</summary>
    public ProtectedPayload? ProtectedOtpCode { get; init; }

    public required DateTime ExpiresAtUtc { get; init; }
    public string? FirstNameHint { get; init; }
}
