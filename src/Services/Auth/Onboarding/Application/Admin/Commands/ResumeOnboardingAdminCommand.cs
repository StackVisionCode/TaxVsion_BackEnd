using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Sagas.Commands;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using Wolverine;

namespace TaxVision.Auth.Onboarding.Application.Admin.Commands;

public sealed record ResumeOnboardingAdminCommand(Guid OnboardingId, PlatformOperatorStamp? Operator = null);

/// <summary>PayFlow (Fase 17) — receptor de <c>POST /auth/onboarding/admin/{id}/resume</c>. Solo la
/// Saga (<see cref="ResumeOnboardingProvisioningCommand"/>) tiene el estado en memoria
/// (Email/OfficeName/etc) para reconstruir el comando M2M exacto — este handler solo valida,
/// resetea el conteo de reintentos (fresh start real de un admin) y despacha.</summary>
public static class ResumeOnboardingAdminHandler
{
    public static async Task<Result> Handle(
        ResumeOnboardingAdminCommand command,
        ITenantOnboardingRepository onboardings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var onboarding = await onboardings.GetByIdAsync(command.OnboardingId, ct);
        if (onboarding is null)
            return Result.Failure(new Error("Onboarding.NotFound", "Onboarding not found."));

        if (onboarding.FailedStep is not (TenantProvisioningStep.Tenant or TenantProvisioningStep.Subscription))
        {
            return Result.Failure(
                new Error(
                    "Onboarding.NotResumable",
                    "This onboarding's failed step cannot be auto-resumed (e.g. TenantAdmin — password reference is single-use). Use force-complete or cancel-and-refund instead."
                )
            );
        }

        var before = OnboardingOperatorAudit.Snapshot(onboarding);
        var resetResult = onboarding.ResetRetryState();
        if (resetResult.IsFailure)
            return resetResult;

        var audit = OnboardingOperatorAudit.Build(
            command.Operator,
            AuthOperatorAudit.OnboardingResumed,
            onboarding,
            before,
            OnboardingOperatorAudit.Snapshot(onboarding)
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(new ResumeOnboardingProvisioningCommand(command.OnboardingId));
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
