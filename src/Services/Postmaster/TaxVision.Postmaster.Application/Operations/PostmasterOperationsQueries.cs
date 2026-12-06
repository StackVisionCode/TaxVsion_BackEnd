using BuildingBlocks.Results;
using TaxVision.Postmaster.Domain.Suppression;

namespace TaxVision.Postmaster.Application.Operations;

/// <summary>Ventana en días hacia atrás desde ahora (1..365) y tope de oficinas (1..200).</summary>
public sealed record GetDeliveryHealthQuery(int SinceDays = 30, int Top = 50);

public sealed record GetTenantBounceSummaryQuery(Guid TenantId, int SinceDays = 30, int Take = 50);

public sealed record ListTenantSuppressionsQuery(
    Guid TenantId,
    SuppressionReason? Reason = null,
    int Page = 1,
    int PageSize = 50
);

public sealed record ListSystemEmailProvidersQuery;

public sealed record GetSystemEmailProviderQuery(string ProviderCode);

internal static class OperationsWindow
{
    public const int MaxDays = 365;

    public static (DateTime From, DateTime To) Of(TimeProvider clock, int sinceDays)
    {
        var to = clock.GetUtcNow().UtcDateTime;
        return (to.AddDays(-Math.Clamp(sinceDays, 1, MaxDays)), to);
    }
}

public static class GetDeliveryHealthHandler
{
    public static Task<DeliveryHealthOverview> Handle(
        GetDeliveryHealthQuery query,
        IPostmasterOperationsReader reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var (from, to) = OperationsWindow.Of(clock, query.SinceDays);
        return reader.GetDeliveryHealthAsync(from, to, Math.Clamp(query.Top, 1, 200), ct);
    }
}

public static class GetTenantBounceSummaryHandler
{
    public static Task<TenantBounceSummary> Handle(
        GetTenantBounceSummaryQuery query,
        IPostmasterOperationsReader reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var (from, to) = OperationsWindow.Of(clock, query.SinceDays);
        return reader.GetTenantBouncesAsync(query.TenantId, from, to, Math.Clamp(query.Take, 1, 200), ct);
    }
}

public static class ListTenantSuppressionsHandler
{
    public static Task<IReadOnlyList<SuppressionEntrySummary>> Handle(
        ListTenantSuppressionsQuery query,
        IPostmasterOperationsReader reader,
        CancellationToken ct
    ) =>
        reader.ListTenantSuppressionsAsync(
            query.TenantId,
            query.Reason,
            Math.Max(query.Page, 1),
            Math.Clamp(query.PageSize, 1, 200),
            ct
        );
}

public static class ListSystemEmailProvidersHandler
{
    public static Task<IReadOnlyList<SystemEmailProviderView>> Handle(
        ListSystemEmailProvidersQuery query,
        IPostmasterOperationsReader reader,
        CancellationToken ct
    ) => reader.ListSystemProvidersAsync(ct);
}

public static class GetSystemEmailProviderHandler
{
    public static async Task<Result<SystemEmailProviderDetail>> Handle(
        GetSystemEmailProviderQuery query,
        IPostmasterOperationsReader reader,
        CancellationToken ct
    )
    {
        var provider = await reader.GetSystemProviderAsync(query.ProviderCode, ct);
        return provider is null
            ? Result.Failure<SystemEmailProviderDetail>(
                new Error("SystemEmailProvider.NotFound", "The system email provider was not found.")
            )
            : Result.Success(provider);
    }
}
