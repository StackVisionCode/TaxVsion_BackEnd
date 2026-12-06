using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;

/// <summary>
/// Un solo camino para el estado administrativo de la oficina: lo usan el consumidor de <c>TenantStatusChanged</c> y
/// la reconciliación diaria contra el directorio de Tenant, así los dos hacen y publican lo mismo.
/// </summary>
public static class TenantAdministrativeStatusSync
{
    public const string ClosedStatus = "Closed";

    public static TenantStatusOutcome Apply(
        TenantSubscription subscription,
        string status,
        bool isActive,
        long? tenantVersion,
        DateTime nowUtc
    ) =>
        subscription.ApplyTenantAdministrativeStatus(
            isActive,
            string.Equals(status, ClosedStatus, StringComparison.OrdinalIgnoreCase),
            tenantVersion,
            nowUtc
        );
}
