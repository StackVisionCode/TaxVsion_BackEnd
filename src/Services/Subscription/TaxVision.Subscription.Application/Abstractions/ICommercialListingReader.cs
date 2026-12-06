using TaxVision.Subscription.Application.Admin.Queries;

namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>
/// V2-F6-L07: listados comerciales de plataforma. Cruza oficinas a propósito y solo lee; cada método devuelve la
/// página y el total.
/// </summary>
public interface ICommercialListingReader
{
    Task<(IReadOnlyList<SubscriberMigrationSummaryResponse> Items, int TotalCount)> ListSubscriberMigrationsAsync(
        Guid planId,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    Task<(IReadOnlyList<PriceMigrationSummaryResponse> Items, int TotalCount)> ListPriceMigrationsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    Task<(IReadOnlyList<AppliedCatalogRevisionResponse> Items, int TotalCount)> ListCatalogRevisionsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    Task<(IReadOnlyList<EntitlementOverrideAdminResponse> Items, int TotalCount)> SearchOverridesAsync(
        EntitlementOverrideFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    Task<(IReadOnlyList<ActiveDiscountAdminResponse> Items, int TotalCount)> ListActiveDiscountsAsync(
        DateTime nowUtc,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Compras del add-on que siguen vigentes (activas o en mora) en todas las oficinas.</summary>
    Task<int> CountActiveAddOnPurchasesAsync(Guid addOnDefinitionId, CancellationToken ct = default);
}
