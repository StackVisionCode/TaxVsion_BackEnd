using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.Admin.Queries;

/// <summary>Cross-tenant — solo PlatformAdmin. Oficinas con el cobro retenido, la más antigua primero.</summary>
public sealed record GetBillingHoldsQuery(int Page, int PageSize);

/// <summary>
/// Una oficina con el cobro retenido: desde cuándo, la versión de Tenant aplicada y si la plataforma la cerró
/// (la suscripción termina al fin del período).
/// </summary>
public sealed record BillingHoldResponse(
    Guid TenantId,
    Guid TenantSubscriptionId,
    string PlanCode,
    string SubscriptionStatus,
    DateTime BillingHeldAtUtc,
    DateTime? BillingHoldReleasedAtUtc,
    long? TenantVersion,
    bool ClosedWithTenant
);

public static class GetBillingHoldsHandler
{
    public static async Task<Result<PagedResult<BillingHoldResponse>>> Handle(
        GetBillingHoldsQuery query,
        IBillingHoldReader holds,
        CancellationToken ct
    )
    {
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize is < 1 or > 100 ? 20 : query.PageSize;

        var (items, totalCount) = await holds.ListAsync(page, pageSize, ct);
        return Result.Success(new PagedResult<BillingHoldResponse>(items, page, pageSize, totalCount));
    }
}
