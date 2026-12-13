using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;

namespace TaxVision.Billing.Infrastructure.Persistence.Purge;

/// <summary>
/// PB-07: las facturas, pagos y recibos del cliente se conservan (importes, números, fechas y líneas), pero el
/// snapshot del cliente queda sin nombre, correo, teléfono, identificador fiscal ni dirección. Se borra su
/// asignación de visibilidad. Los PDF los borra CloudStorage. El texto libre (notas, motivos) se vacía y los conceptos
/// dejan de nombrar al cliente.
/// </summary>
public sealed class BillingCustomerErasureParticipant(BillingDbContext db) : ICustomerErasureParticipant
{
    public const string ServiceName = "Billing";

    /// <summary>Lo que se conserva por ley: los importes de las facturas.</summary>
    public const string InvoiceAmounts = "InvoiceAmounts";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var invoices = await db
            .Invoices.IgnoreQueryFilters()
            .Include(i => i.StatusChanges)
            .Include(i => i.Payments)
            .AsSplitQuery()
            .Where(i => i.TenantId == tenantId && i.CustomerId == customerId)
            .ToListAsync(ct);

        long anonymized = invoices.Count(i => i.EraseCustomerData(CustomerErasureAcknowledgement.ErasedDisplayName));

        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        long deleted = await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(anonymized, deleted, Retained: invoices.Count > 0 ? [InvoiceAmounts] : []);
    }
}
