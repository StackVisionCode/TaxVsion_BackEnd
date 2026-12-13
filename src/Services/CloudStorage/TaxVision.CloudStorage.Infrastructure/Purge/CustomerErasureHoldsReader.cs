using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Purge;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Purge;

/// <summary>PB-07: cuenta los archivos del cliente (dueño o relacionado) que están en legal hold.</summary>
public sealed class CustomerErasureHoldsReader(CloudStorageDbContext db) : ICustomerErasureHoldsReader
{
    public Task<int> CountLegalHeldFilesAsync(Guid tenantId, Guid customerId, CancellationToken ct) =>
        db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                f =>
                    f.TenantId == tenantId
                    && f.IsLegalHeld
                    && (
                        (f.OwnerType == OwnerType.Customer && f.OwnerId == customerId)
                        || f.RelatedCustomerId == customerId
                    ),
                ct
            );
}
