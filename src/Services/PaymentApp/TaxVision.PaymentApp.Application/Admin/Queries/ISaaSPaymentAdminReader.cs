using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Filtro del listado de webhooks con problemas (NEW-PAY-11).</summary>
public sealed record WebhookEventAdminFilter(
    IReadOnlyList<WebhookEventStatus> Statuses,
    PaymentProviderCode? Provider,
    DateTime? From,
    DateTime? To
);

/// <summary>Fila de webhook sin payload ni firma; la oficina sale del cobro relacionado.</summary>
public sealed record WebhookEventRow(
    Guid Id,
    PaymentProviderCode Provider,
    string ProviderEventId,
    string EventType,
    WebhookEventStatus Status,
    string? ProcessingError,
    DateTime ReceivedAtUtc,
    DateTime? ProcessedAtUtc,
    Guid? PaymentId,
    Guid? TenantId
);

/// <summary>Fecha por la que filtran <c>from</c>/<c>to</c> en el listado de plataforma.</summary>
public enum SaaSPaymentDateField
{
    Created = 1,
    Paid = 2,
}

public sealed record SaaSPaymentAdminFilter(
    Guid? TenantId,
    PaymentStatus? Status,
    SaaSPaymentType? Type,
    DateTime? From,
    DateTime? To,
    SaaSPaymentDateField DateField
);

/// <summary>Suma de importes de un mes, tipo de cobro y moneda.</summary>
public sealed record RevenueRow(
    int Year,
    int Month,
    SaaSPaymentType Type,
    string Currency,
    long AmountCents,
    int Count
);

public sealed record SaaSPaymentStatusCounts(
    int Succeeded,
    int Failed,
    int InDunning,
    int Refunded,
    int PartiallyRefunded,
    int ChargedBack,
    int ReviewPending
);

/// <summary>Método guardado de una oficina con el proveedor de su cliente.</summary>
public sealed record SavedMethodRow(PaymentProviderCode Provider, TenantSavedPaymentMethod Method);

/// <summary>Lecturas cross-tenant de cobros para la consola de plataforma; la implementa Infrastructure.</summary>
public interface ISaaSPaymentAdminReader
{
    Task<(IReadOnlyList<SaaSPayment> Items, int TotalCount)> SearchAsync(
        SaaSPaymentAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Cobros pagados en el rango, por fecha de pago.</summary>
    Task<IReadOnlyList<RevenueRow>> SumPaidAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    /// <summary>Reembolsos emitidos en el rango, por fecha de reembolso y tipo del cobro original.</summary>
    Task<IReadOnlyList<RevenueRow>> SumRefundedAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    /// <summary>Cobros creados en el rango, por estado.</summary>
    Task<SaaSPaymentStatusCounts> CountByStatusAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);

    /// <summary>Auditoría propia de un cobro, en orden.</summary>
    Task<IReadOnlyList<PaymentAuditEntry>> ListAuditAsync(Guid paymentId, CancellationToken ct = default);

    /// <summary>Métodos guardados de la oficina (todos los proveedores).</summary>
    Task<IReadOnlyList<SavedMethodRow>> ListSavedMethodsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Webhooks en los estados pedidos, del más reciente al más viejo, con total.</summary>
    Task<(IReadOnlyList<WebhookEventRow> Items, int TotalCount)> SearchWebhooksAsync(
        WebhookEventAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    );
}
