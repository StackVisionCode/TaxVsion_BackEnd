using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Admin;

/// <summary>V2-F2-L04: registro de operador de las acciones sobre un alta. Solo estado y paso, nunca datos del comprador.</summary>
internal static class OnboardingOperatorAudit
{
    public static object Snapshot(TenantOnboarding onboarding) =>
        new
        {
            status = onboarding.Status.ToString(),
            currentStep = onboarding.CurrentStep.ToString(),
            failedStep = onboarding.FailedStep?.ToString(),
        };

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        TenantOnboarding onboarding,
        object? before = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, AuthOperatorAudit.OnboardingResource, onboarding.Id.ToString())
            {
                TargetTenantId = onboarding.TenantId,
                Reason = AuthOperatorAudit.ReasonOf(reason),
                Before = before,
                After = after,
                IsSensitiveRead = sensitiveRead,
            }
        );
}
