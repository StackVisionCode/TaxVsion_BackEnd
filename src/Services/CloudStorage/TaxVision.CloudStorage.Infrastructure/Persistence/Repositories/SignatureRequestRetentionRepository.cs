using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Files.SignedDocuments;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

// Llega por consumidores sin tenant en contexto: filtra por tenant explícito.
public sealed class SignatureRequestRetentionRepository(CloudStorageDbContext db) : ISignatureRequestRetentionRepository
{
    public Task<SignatureRequestRetention?> GetAsync(Guid tenantId, Guid signatureRequestId, CancellationToken ct) =>
        db
            .SignatureRequestRetentions.IgnoreQueryFilters()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == signatureRequestId, ct);

    public void Add(SignatureRequestRetention retention) => db.SignatureRequestRetentions.Add(retention);

    public void Remove(SignatureRequestRetention retention) => db.SignatureRequestRetentions.Remove(retention);

    public async Task<IReadOnlyList<FileObject>> ListFilesForPurgeAsync(
        Guid tenantId,
        Guid signatureRequestId,
        IReadOnlyCollection<Guid> signatureImageFileIds,
        CancellationToken ct
    )
    {
        var imageIds = signatureImageFileIds.ToList();
        return await db
            .Files.IgnoreQueryFilters()
            .Where(file =>
                file.TenantId == tenantId
                && (
                    (
                        file.SourceResourceType == SignedDocumentGuard.SignatureRequestResource
                        && file.SourceResourceId == signatureRequestId
                    )
                    || (
                        imageIds.Contains(file.Id)
                        && file.OwnerType == OwnerType.Signature
                        && file.FolderType == FolderType.Signatures
                    )
                )
            )
            .ToListAsync(ct);
    }
}
