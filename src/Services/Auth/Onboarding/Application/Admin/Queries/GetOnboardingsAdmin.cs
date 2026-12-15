using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Admin.Queries;

public sealed record GetOnboardingsAdminQuery(
    TenantOnboardingStatus? Status,
    int Page,
    int PageSize,
    SignUpAdminView? View = null,
    string? Search = null
);

/// <param name="AmountPaidCents">Null en las altas viejas, que no guardaban el monto: está en su pago.</param>
public sealed record OnboardingAdminSummaryResponse(
    Guid Id,
    string Email,
    string Status,
    PaidSignUpStage? Stage,
    Guid PlanId,
    string? PlanName,
    string BillingCycle,
    string? OfficeName,
    Guid? TenantId,
    Guid? PaymentId,
    string? PaymentStatus,
    DateTime? PaidAtUtc,
    long? AmountPaidCents,
    string? Currency,
    TenantProvisioningStep CurrentStep,
    TenantProvisioningStep? FailedStep,
    string? FailureCode,
    int RetryAttempt,
    DateTime? NextRetryAtUtc,
    DateTime? RegistrationLinkExpiresAtUtc,
    DateTime CreatedAtUtc,
    DateTime? ProvisioningStartedAtUtc
);

/// <summary>PayFlow (Fase 17) — receptor de <c>GET /auth/onboarding/admin</c>.</summary>
public static class GetOnboardingsAdminHandler
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const int MaxSearchLength = 120;

    public static async Task<Result<PagedResult<OnboardingAdminSummaryResponse>>> Handle(
        GetOnboardingsAdminQuery query,
        ITenantOnboardingRepository onboardings,
        IPlanCatalogClient planCatalog,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var filter = FilterOf(query, clock.GetUtcNow().UtcDateTime);
        var (items, totalCount) = await onboardings.SearchAdminAsync(filter, ct);
        var planNames = await PlanNamesAsync(items, planCatalog, ct);

        var rows = items.Select(item => ToSummary(item, planNames[item.PlanId], filter.NowUtc)).ToList();
        return Result.Success(
            new PagedResult<OnboardingAdminSummaryResponse>(rows, filter.Page, filter.PageSize, totalCount)
        );
    }

    private static SignUpAdminFilter FilterOf(GetOnboardingsAdminQuery query, DateTime nowUtc)
    {
        var search = query.Search?.Trim();
        if (search is { Length: > MaxSearchLength })
            search = search[..MaxSearchLength];

        return new SignUpAdminFilter(
            query.Status,
            query.View,
            search,
            nowUtc,
            query.Page <= 0 ? 1 : query.Page,
            query.PageSize <= 0 ? DefaultPageSize : Math.Min(query.PageSize, MaxPageSize)
        );
    }

    // Una página repite pocos planes: se pide cada uno una sola vez.
    private static async Task<Dictionary<Guid, string?>> PlanNamesAsync(
        IReadOnlyList<TenantOnboarding> items,
        IPlanCatalogClient planCatalog,
        CancellationToken ct
    )
    {
        var names = new Dictionary<Guid, string?>();
        foreach (var planId in items.Select(item => item.PlanId).Distinct())
            names[planId] = await planCatalog.GetPlanNameAsync(planId, ct);
        return names;
    }

    private static OnboardingAdminSummaryResponse ToSummary(
        TenantOnboarding onboarding,
        string? planName,
        DateTime nowUtc
    ) =>
        new(
            onboarding.Id,
            onboarding.Email,
            onboarding.Status.ToString(),
            onboarding.PaidStageAt(nowUtc),
            onboarding.PlanId,
            planName,
            onboarding.BillingCycle,
            onboarding.OfficeName,
            onboarding.TenantId,
            onboarding.PaymentId,
            onboarding.PaymentStatus,
            onboarding.PaymentCompletedAtUtc,
            onboarding.PaymentCompletedAtUtc is null ? null : onboarding.NetAmountCents,
            onboarding.Currency,
            onboarding.CurrentStep,
            onboarding.FailedStep,
            onboarding.FailureCode,
            onboarding.RetryAttempt,
            onboarding.NextRetryAtUtc,
            onboarding.RegistrationTokenExpiresAtUtc,
            onboarding.CreatedAtUtc,
            onboarding.ProvisioningStartedAtUtc
        );
}
