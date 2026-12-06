using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.PaymentClient.Domain.TenantPayments;

namespace TaxVision.PaymentClient.Application.Admin.Queries;

/// <summary>
/// <paramref name="TenantId"/> nulo trae todos los tenants — solo alcanzable con <c>platform.billing.read</c>.
/// Con <paramref name="Operator"/> es lectura sensible de clientes finales (V2-F2-L06); <paramref name="IsExport"/>
/// distingue el export del listado y usa su propio tope.
/// </summary>
public sealed record SearchTenantPaymentsAdminQuery(
    Guid? TenantId,
    PaymentStatus? Status,
    DateTime? From,
    DateTime? To,
    int Page,
    int PageSize,
    PlatformOperatorStamp? Operator = null,
    bool IsExport = false
);
