using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using Wolverine;

namespace TaxVision.Auth.Onboarding.Application.Admin.Commands;

public sealed record ForceCompleteOnboardingAdminCommand(
    Guid OnboardingId,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>PayFlow (Fase 17) — receptor de <c>POST /auth/onboarding/admin/{id}/force-complete</c>.
/// Cierre administrativo excepcional — ver doc-comment de <c>TenantOnboarding.AdminForceComplete</c>
/// para las precondiciones (Tenant/TenantAdmin/Subscription deben existir).</summary>
public static class ForceCompleteOnboardingAdminHandler
{
    public static async Task<Result> Handle(
        ForceCompleteOnboardingAdminCommand command,
        ITenantOnboardingRepository onboardings,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.Reason))
            return Result.Failure(new Error("Onboarding.ForceCompleteReasonRequired", "A reason is required."));

        var onboarding = await onboardings.GetByIdAsync(command.OnboardingId, ct);
        if (onboarding is null)
            return Result.Failure(new Error("Onboarding.NotFound", "Onboarding not found."));

        var before = OnboardingOperatorAudit.Snapshot(onboarding);
        var result = onboarding.AdminForceComplete(command.Reason, DateTime.UtcNow);
        if (result.IsFailure)
            return result;

        var audit = OnboardingOperatorAudit.Build(
            command.Operator,
            AuthOperatorAudit.OnboardingForceCompleted,
            onboarding,
            before,
            OnboardingOperatorAudit.Snapshot(onboarding),
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
