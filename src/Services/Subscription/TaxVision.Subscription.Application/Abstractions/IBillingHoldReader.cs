using TaxVision.Subscription.Application.Admin.Queries;

namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>Lectura global (todas las oficinas) de los cobros retenidos por la plataforma. Solo lectura.</summary>
public interface IBillingHoldReader
{
    Task<(IReadOnlyList<BillingHoldResponse> Items, int TotalCount)> ListAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    );
}
