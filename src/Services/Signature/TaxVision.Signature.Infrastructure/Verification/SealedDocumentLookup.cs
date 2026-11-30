using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Verification;

/// <summary>
/// Sin sesión no hay filtro global por oficina: se quita y se pone explícito con la oficina del subdominio. Solo
/// lee el «Sealed SHA-256» de documentos sellados y devuelve una proyección mínima.
/// </summary>
public sealed class SealedDocumentLookup(SignatureDbContext db) : ISealedDocumentLookup
{
    public async Task<SealedDocumentMatch?> FindSealedAsync(Guid tenantId, string sealedSha256, CancellationToken ct)
    {
        var sealedDocument = await db
            .RequestDocuments.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(document =>
                document.SealedFileId != null
                && document.SealedAtUtc != null
                && document.DocumentHashPost!.Value == sealedSha256
            )
            .Join(
                db.SignatureRequests.IgnoreQueryFilters().Where(request => request.TenantId == tenantId),
                document => document.SignatureRequestId,
                request => request.Id,
                (document, request) =>
                    new
                    {
                        RequestId = request.Id,
                        request.PublicReference,
                        SealedAtUtc = document.SealedAtUtc!.Value,
                        document.SealLevel,
                    }
            )
            .OrderByDescending(match => match.SealedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (sealedDocument is null)
            return null;

        var officeName = await db
            .TenantBrandingRefs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(branding => branding.TenantId == tenantId)
            .Select(branding => branding.DisplayName ?? branding.OfficeName)
            .FirstOrDefaultAsync(ct);

        return new SealedDocumentMatch(
            string.IsNullOrWhiteSpace(officeName) ? null : officeName,
            DateTime.SpecifyKind(sealedDocument.SealedAtUtc, DateTimeKind.Utc),
            sealedDocument.PublicReference?.Value ?? RequestReference.LegacyFor(sealedDocument.RequestId),
            sealedDocument.SealLevel
        );
    }
}
