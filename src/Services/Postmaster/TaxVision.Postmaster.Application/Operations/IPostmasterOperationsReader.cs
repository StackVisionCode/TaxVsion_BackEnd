using TaxVision.Postmaster.Domain.Suppression;

namespace TaxVision.Postmaster.Application.Operations;

/// <summary>V2-F8-L06: lectura cross-tenant de la consola de plataforma. Solo metadatos; direcciones enmascaradas.</summary>
public interface IPostmasterOperationsReader
{
    Task<DeliveryHealthOverview> GetDeliveryHealthAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int top,
        CancellationToken ct
    );

    Task<TenantBounceSummary> GetTenantBouncesAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        int take,
        CancellationToken ct
    );

    Task<IReadOnlyList<SuppressionEntrySummary>> ListTenantSuppressionsAsync(
        Guid tenantId,
        SuppressionReason? reason,
        int page,
        int pageSize,
        CancellationToken ct
    );

    Task<IReadOnlyList<SystemEmailProviderView>> ListSystemProvidersAsync(CancellationToken ct);

    Task<SystemEmailProviderDetail?> GetSystemProviderAsync(string providerCode, CancellationToken ct);
}
