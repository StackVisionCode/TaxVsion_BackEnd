using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>
/// <paramref name="TenantId"/> nulo trae todos los tenants — solo alcanzable con <c>platform.billing.read</c>,
/// nunca por el flujo normal tenant-scoped. Con <paramref name="Operator"/> (solo el export) es lectura sensible
/// (V2-F2-L06). <paramref name="IsExport"/> usa el tope del export en lugar del de página.
/// </summary>
public sealed record SearchSaaSPaymentsAdminQuery(
    Guid? TenantId,
    PaymentStatus? Status,
    SaaSPaymentType? Type,
    DateTime? From,
    DateTime? To,
    int Page,
    int PageSize,
    PlatformOperatorStamp? Operator = null,
    bool IsExport = false,
    SaaSPaymentDateField DateField = SaaSPaymentDateField.Created
);
