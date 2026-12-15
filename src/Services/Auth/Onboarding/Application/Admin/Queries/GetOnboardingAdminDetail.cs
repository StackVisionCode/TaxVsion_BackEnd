using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using Wolverine;

namespace TaxVision.Auth.Onboarding.Application.Admin.Queries;

public sealed record GetOnboardingAdminDetailQuery(Guid OnboardingId, PlatformOperatorStamp? Operator = null);

/// <summary>Lo que el estado del alta permite hacer ahora; cada acción la vuelve a comprobar al ejecutarse.</summary>
public sealed record OnboardingAdminActions(
    bool SendRegistrationLink,
    bool RetrySetup,
    bool CorrectSetup,
    bool ForceComplete,
    bool CancelAndRefund,
    bool ResendReceipt
);

/// <param name="AmountPaidCents">Null en las altas viejas, que no guardaban el monto: está en su pago.</param>
public sealed record OnboardingAdminDetailResponse(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string Status,
    PaidSignUpStage? Stage,
    Guid PlanId,
    string? PlanName,
    string BillingCycle,
    string? OfficeName,
    string? RequestedSubdomain,
    TenantProvisioningStep CurrentStep,
    TenantProvisioningStep? FailedStep,
    string? FailureCode,
    string? FailureReason,
    int RetryAttempt,
    DateTime? NextRetryAtUtc,
    Guid? TenantId,
    Guid? UserId,
    Guid? SubscriptionId,
    Guid? PaymentId,
    string? PaymentReference,
    string? PaymentStatus,
    DateTime? PaidAtUtc,
    long? AmountPaidCents,
    long? DiscountCents,
    string? Currency,
    bool HasReceipt,
    DateTime? RegistrationEmailSentAtUtc,
    DateTime? RegistrationLinkExpiresAtUtc,
    DateTime CreatedAtUtc,
    DateTime? ProvisioningStartedAtUtc,
    DateTime? RegistrationCompletedAtUtc,
    OnboardingAdminActions Actions
);

/// <summary>PayFlow (Fase 17) — receptor de <c>GET /auth/onboarding/admin/{id}</c>.</summary>
public static class GetOnboardingAdminDetailHandler
{
    public static async Task<Result<OnboardingAdminDetailResponse>> Handle(
        GetOnboardingAdminDetailQuery query,
        ITenantOnboardingRepository onboardings,
        IPlanCatalogClient planCatalog,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var onboarding = await onboardings.GetByIdAsync(query.OnboardingId, ct);
        if (onboarding is null)
            return Result.Failure<OnboardingAdminDetailResponse>(
                new Error("Onboarding.NotFound", "Onboarding not found.")
            );

        // V2-F2-L04: ver el detalle (correo, nombre, pago) es lectura sensible; se registra por outbox.
        var audit = OnboardingOperatorAudit.Build(
            query.Operator,
            AuthOperatorAudit.OnboardingViewed,
            onboarding,
            sensitiveRead: true
        );
        if (audit.IsFailure)
            return Result.Failure<OnboardingAdminDetailResponse>(audit.Error);
        if (audit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(audit.Value);
        }

        var planName = await planCatalog.GetPlanNameAsync(onboarding.PlanId, ct);
        return Result.Success(ToDetail(onboarding, planName, clock.GetUtcNow().UtcDateTime));
    }

    private static OnboardingAdminDetailResponse ToDetail(
        TenantOnboarding onboarding,
        string? planName,
        DateTime nowUtc
    )
    {
        var isPaid = onboarding.PaymentCompletedAtUtc is not null;
        return new OnboardingAdminDetailResponse(
            onboarding.Id,
            onboarding.Email,
            onboarding.FirstName,
            onboarding.LastName,
            onboarding.Status.ToString(),
            onboarding.PaidStageAt(nowUtc),
            onboarding.PlanId,
            planName,
            onboarding.BillingCycle,
            onboarding.OfficeName,
            onboarding.RequestedSubdomain,
            onboarding.CurrentStep,
            onboarding.FailedStep,
            onboarding.FailureCode,
            onboarding.FailureReason,
            onboarding.RetryAttempt,
            onboarding.NextRetryAtUtc,
            onboarding.TenantId,
            onboarding.UserId,
            onboarding.SubscriptionId,
            onboarding.PaymentId,
            onboarding.PaymentReference,
            onboarding.PaymentStatus,
            onboarding.PaymentCompletedAtUtc,
            isPaid ? onboarding.NetAmountCents : null,
            isPaid ? onboarding.TotalDiscountCents : null,
            onboarding.Currency,
            onboarding.ReceiptFileId is not null,
            onboarding.RegistrationEmailSentAtUtc,
            onboarding.RegistrationTokenExpiresAtUtc,
            onboarding.CreatedAtUtc,
            onboarding.ProvisioningStartedAtUtc,
            onboarding.RegistrationCompletedAtUtc,
            new OnboardingAdminActions(
                SendRegistrationLink: onboarding.CanReissueRegistrationLink,
                RetrySetup: onboarding.CanResumeProvisioning,
                CorrectSetup: onboarding.CanCorrectProvisioningInputs,
                ForceComplete: onboarding.CanForceComplete,
                CancelAndRefund: onboarding.CanBeRefunded,
                ResendReceipt: isPaid
            )
        );
    }
}
