using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;

namespace TaxVision.CloudStorage.Application.Administration;

/// <summary>
/// Cuánto ocupa y cuánto le queda a una oficina. Lo piden por M2M Subscription, antes de bajarle el almacenamiento, y
/// Communication, antes de empezar una grabación.
/// </summary>
public sealed record GetTenantStorageUsedQuery(Guid TenantId);

public sealed record TenantStorageUsedResponse(
    Guid TenantId,
    long UsedBytes,
    long ReservedBytes,
    long MaxBytes = 0,
    long AvailableBytes = 0,
    bool IsSuspended = false,
    bool IsProvisioned = false
);

public static class GetTenantStorageUsedHandler
{
    public static async Task<Result<TenantStorageUsedResponse>> Handle(
        GetTenantStorageUsedQuery query,
        IStorageLimitRepository limits,
        CancellationToken ct
    )
    {
        // Sin cuota aprovisionada no pudo subir archivos: ocupa cero.
        var limit = await limits.GetAsync(query.TenantId, ct);
        return Result.Success(
            limit is null
                ? new TenantStorageUsedResponse(query.TenantId, 0, 0)
                : new TenantStorageUsedResponse(
                    query.TenantId,
                    limit.UsedBytes,
                    limit.ReservedBytes,
                    limit.MaxBytes,
                    limit.AvailableBytes,
                    limit.IsSuspended,
                    IsProvisioned: true
                )
        );
    }
}
