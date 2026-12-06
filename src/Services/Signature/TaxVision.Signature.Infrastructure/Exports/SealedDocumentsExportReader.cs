using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Exports;

/// <summary>Solo solicitudes completadas de la oficina indicada y solo documentos ya sellados; sin seguimiento.</summary>
public sealed class SealedDocumentsExportReader(SignatureDbContext db) : ISealedDocumentsExportReader
{
    public async Task<IReadOnlyList<SealedDocumentExportRow>> ListAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        int take,
        CancellationToken ct
    )
    {
        var rows = await db
            .SignatureRequests.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(request =>
                request.TenantId == tenantId
                && request.Status == SignatureRequestStatus.Completed
                && request.CompletedAtUtc >= fromUtc
                && request.CompletedAtUtc < toUtc
            )
            .Join(
                db.RequestDocuments.IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(document => document.SealedFileId != null),
                request => request.Id,
                document => document.SignatureRequestId,
                (request, document) =>
                    new
                    {
                        RequestId = request.Id,
                        request.PublicReference,
                        RequestTitle = request.Title,
                        CompletedAtUtc = request.CompletedAtUtc!.Value,
                        DocumentId = document.Id,
                        document.Order,
                        DocumentTitle = document.Title,
                        SealedFileId = document.SealedFileId!.Value,
                    }
            )
            .OrderBy(row => row.CompletedAtUtc)
            .ThenBy(row => row.RequestId)
            .ThenBy(row => row.Order)
            .Take(take)
            .ToListAsync(ct);

        return rows.Select(row => new SealedDocumentExportRow(
                row.RequestId,
                row.PublicReference?.Value ?? RequestReference.LegacyFor(row.RequestId),
                row.RequestTitle,
                row.DocumentId,
                row.Order,
                row.DocumentTitle,
                row.SealedFileId,
                DateTime.SpecifyKind(row.CompletedAtUtc, DateTimeKind.Utc)
            ))
            .ToList();
    }
}
