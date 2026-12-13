using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Purge;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Purge;

/// <summary>
/// PB-07: solicitudes del cliente en legal hold y la fecha de la última declaración firmada (solicitud completada
/// con un formulario oficial del IRS: 1040, 8453, 8878/8879, por su marca o por su nombre).
/// </summary>
public sealed class CustomerErasureHoldsReader(SignatureDbContext db) : ICustomerErasureHoldsReader
{
    public async Task<CustomerErasureHoldsResponse> ReadAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var requests = db
            .SignatureRequests.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.Signers.Any(s => s.MappedCustomerId == customerId));

        var legalHolds = await requests.CountAsync(r => r.LegalHold, ct);
        var completed = await requests
            .Where(r => r.Status == SignatureRequestStatus.Completed && r.CompletedAtUtc != null)
            .Select(r => new
            {
                r.Title,
                r.CompletedAtUtc,
                Documents = r.Documents.Select(d => new { d.Title, d.FormHint }).ToList(),
            })
            .ToListAsync(ct);
        // Las firmadas antes de guardar la marca se reconocen por el nombre: ante la duda, no se borra.
        var lastReturn = completed
            .Where(r =>
                OfficialFormCatalog.FromText(r.Title) != null
                || r.Documents.Any(d => d.FormHint != null || OfficialFormCatalog.FromText(d.Title) != null)
            )
            .Max(r => r.CompletedAtUtc);
        return new CustomerErasureHoldsResponse(legalHolds, lastReturn);
    }
}
