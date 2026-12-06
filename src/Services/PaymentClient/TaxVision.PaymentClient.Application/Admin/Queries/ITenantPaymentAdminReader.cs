using TaxVision.PaymentClient.Domain.TenantPayments;

namespace TaxVision.PaymentClient.Application.Admin.Queries;

/// <summary>GMV de un mes y moneda: cobrado a clientes, fee de plataforma, cobros pagados y fallidos.</summary>
public sealed record ClientPaymentsMonth(
    int Year,
    int Month,
    string Currency,
    long GmvCents,
    long PlatformFeeCents,
    int Payments,
    int Failed
);

/// <summary>Lecturas cross-tenant de cobros a clientes para la consola de plataforma; la implementa Infrastructure.</summary>
public interface ITenantPaymentAdminReader
{
    /// <summary><paramref name="tenantId"/> nulo trae todas las oficinas.</summary>
    Task<(IReadOnlyList<TenantPayment> Items, int TotalCount)> SearchAsync(
        Guid? tenantId,
        PaymentStatus? status,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Pagados por fecha de pago y fallidos por fecha de creación, en el rango.</summary>
    Task<IReadOnlyList<ClientPaymentsMonth>> GmvByMonthAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    );
}
