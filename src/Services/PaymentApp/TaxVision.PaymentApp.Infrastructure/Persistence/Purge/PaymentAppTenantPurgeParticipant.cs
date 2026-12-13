using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.Billing;
using TaxVision.PaymentApp.Domain.Permissions;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.RateLimiting;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.Tenants;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de una oficina en la base de PaymentApp, salvo los cobros de TaxOffix a la oficina
/// (excepción legal <c>taxoffix_invoices</c>). Antes de borrar lo local borra en el proveedor el customer de la oficina
/// y sus métodos guardados (CP-06).
/// </summary>
public sealed class PaymentAppTenantPurgeParticipant(PaymentAppDbContext db, IPaymentAdapterFactory adapters)
    : ITenantPurgeParticipant
{
    public const string ServiceName = "PaymentApp";

    public string Service => ServiceName;

    /// <summary>Lo que se borra, hijas primero.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(TenantSavedPaymentMethod),
        typeof(TenantProviderCustomer),
        typeof(TenantBillingPreferenceProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(Tenant),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Excepción legal taxoffix_invoices (líneas y promociones van dentro del cobro).
            [typeof(SaaSPayment)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
            [typeof(SaaSPaymentAttempt)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
            [typeof(RefundRequest)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
            [typeof(RefundLine)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
            [typeof(PaymentAuditEntry)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
            // Sin TenantId: avisos del proveedor ligados a los cobros conservados.
            [typeof(WebhookEvent)] = "Provider webhooks of the retained charges (no TenantId).",
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        await DeleteAtProvidersAsync(tenantId, ct);

        long deleted = await db.Set<TenantSavedPaymentMethod>()
            .IgnoreQueryFilters()
            .Where(m =>
                m.TenantId == tenantId
                || db.TenantProviderCustomers.IgnoreQueryFilters()
                    .Any(c => c.Id == m.TenantProviderCustomerId && c.TenantId == tenantId)
            )
            .ExecuteDeleteAsync(ct);
        deleted += await ByTenant<TenantProviderCustomer>(tenantId, ct);
        deleted += await ByTenant<TenantBillingPreferenceProjection>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        // Proyección local de la oficina (nombre, EIN, dirección); la fila maestra la conserva Tenant.
        deleted += await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // CP-06: antes de perder las referencias. Si el proveedor falla, la purga falla entera y el reintento la repite.
    private async Task DeleteAtProvidersAsync(Guid tenantId, CancellationToken ct)
    {
        var customers = await db
            // IgnoreQueryFilters: purga, la oficina va en el predicado
            .TenantProviderCustomers.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(c => c.SavedMethods)
            .Where(c => c.TenantId == tenantId)
            .ToListAsync(ct);
        foreach (var customer in customers)
        {
            var adapter = adapters.Resolve(customer.ProviderCode);
            // Mejor esfuerzo: al borrar el customer el proveedor también suelta sus métodos.
            foreach (var method in customer.SavedMethods.Where(m => !m.IsDetached))
                await adapter.DetachPaymentMethodAsync(method.MethodReference, ct);

            if (adapter is not IProviderCustomerDeletion deletion)
                continue;
            var result = await deletion.DeleteCustomerAsync(customer.CustomerReference.Value, ct);
            if (result.IsFailure)
                throw new InvalidOperationException(
                    $"Could not delete the {customer.ProviderCode} customer of tenant {tenantId}: {result.Error.Code}."
                );
        }
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
