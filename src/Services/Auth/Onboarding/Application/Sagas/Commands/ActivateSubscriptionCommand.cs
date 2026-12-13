using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Sagas.Commands;

public sealed record ActivateSubscriptionCommand(
    Guid OnboardingId,
    Guid TenantId,
    Guid PlanId,
    string BillingCycle,
    Guid OwnerUserId,
    bool AutoRenewRequested = false,
    // Código de N meses o para siempre usado en el alta.
    OnboardingRecurringDiscount? RecurringDiscount = null,
    // D-65: evidencia del cobro automático para el mandato de Subscription.
    AutoRenewConsent? AutoRenewConsent = null
);

/// <summary>PayFlow (Fase 15) — tercer paso de la Saga: dispara la activación de la suscripción
/// (Active, no Trialing) vía M2M fire-and-forget. La Saga avanza cuando le llega
/// <c>SubscriptionActivatedForOnboardingIntegrationEvent</c>.</summary>
public static class ActivateSubscriptionHandler
{
    public static async Task<OnboardingProvisioningStepFailedIntegrationEvent?> Handle(
        ActivateSubscriptionCommand command,
        ISubscriptionActivationClient client,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var result = await client.ActivateAsync(
            new ActivateSubscriptionForOnboardingRequest(
                command.OnboardingId,
                command.TenantId,
                command.PlanId,
                command.BillingCycle,
                command.OwnerUserId,
                command.AutoRenewRequested,
                command.RecurringDiscount,
                command.AutoRenewConsent
            ),
            ct
        );

        if (result.IsSuccess)
            return null;

        return new OnboardingProvisioningStepFailedIntegrationEvent
        {
            TenantId = PlatformTenant.Id,
            OnboardingId = command.OnboardingId,
            FailedStep = TenantProvisioningStep.Subscription.ToString(),
            FailureCode = result.Error.Code,
            FailureReason = result.Error.Message,
            CorrelationId = correlation.CorrelationId,
        };
    }
}
