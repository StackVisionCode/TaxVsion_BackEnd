using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

public static class PreviewPriceMigrationHandler
{
    public static Task<Result<PriceMigrationPreview>> Handle(
        PreviewPriceMigrationQuery query,
        PriceMigrationPlanner planner,
        CancellationToken ct
    ) => planner.PreviewAsync(query.Kind, query.Key, query.NoticeDays, DateTime.UtcNow, ct);
}
