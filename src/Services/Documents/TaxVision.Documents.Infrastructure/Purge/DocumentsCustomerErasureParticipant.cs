using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Documents.Application.Generations.ClientFormSummary;
using TaxVision.Documents.Infrastructure.Persistence;

namespace TaxVision.Documents.Infrastructure.Purge;

/// <summary>
/// PB-07: borra las generaciones cuyo dueño es el cliente (resúmenes de formularios). Los PDF los borra CloudStorage.
/// Las de facturas no nombran al cliente (dueño Invoice, archivo "invoice-{número}.pdf"): Billing conserva el importe
/// y quita el nombre; los recibos SaaS y de alta son de la oficina, no del cliente.
/// </summary>
public sealed class DocumentsCustomerErasureParticipant(DocumentsDbContext db) : ICustomerErasureParticipant
{
    public string Service => "Documents";

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        long deleted = await db
            .DocumentGenerations.IgnoreQueryFilters()
            .Where(g =>
                g.TenantId == tenantId
                && g.Owner.OwnerType == GenerateClientFormSummaryDocumentHandler.OwnerTypeCustomer
                && g.Owner.OwnerId == customerId
            )
            .ExecuteDeleteAsync(ct);

        return new CustomerErasureOutcome(0, deleted);
    }
}
