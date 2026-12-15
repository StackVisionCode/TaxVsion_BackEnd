using BuildingBlocks.Results;
using TaxVision.Auth.Onboarding.Application.Abstractions;

namespace TaxVision.Auth.Onboarding.Application.Admin.Queries;

public sealed record GetPaidSignUpCountsAdminQuery;

/// <summary>Receptor de <c>GET /auth/onboarding/admin/summary</c>: altas cobradas sin terminar, por etapa.</summary>
public static class GetPaidSignUpCountsAdminHandler
{
    public static async Task<Result<PaidSignUpCounts>> Handle(
        GetPaidSignUpCountsAdminQuery query,
        ITenantOnboardingRepository onboardings,
        TimeProvider clock,
        CancellationToken ct
    ) => Result.Success(await onboardings.CountPaidUnfinishedAsync(clock.GetUtcNow().UtcDateTime, ct));
}
