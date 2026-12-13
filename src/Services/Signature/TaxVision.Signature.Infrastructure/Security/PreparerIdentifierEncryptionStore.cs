using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Security;

/// <summary>
/// F3-01 (SP-31): cifra el PTIN/EFIN del preparador que quedó en claro. Un valor en claro mide como
/// mucho <see cref="PreparerInfo.MaxIdentifierLength"/>; uno cifrado siempre mide más.
/// </summary>
public sealed class PreparerIdentifierEncryptionStore(SignatureDbContext db)
{
    public async Task<long> EncryptLegacyAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (!db.EncryptsPreparerIdentifier)
            return 0;

        long total = 0;
        var seen = new HashSet<Guid>();
        while (true)
        {
            var ids = await db
                .Database.SqlQuery<Guid>(
                    $"SELECT TOP ({batchSize}) Id AS Value FROM dbo.SignatureRequests WHERE Preparer_PtinOrEfin IS NOT NULL AND LEN(Preparer_PtinOrEfin) <= {PreparerInfo.MaxIdentifierLength} ORDER BY Id"
                )
                .ToListAsync(ct);
            // Sin avance (un cifrado que no alarga el valor) se corta para no girar en vano.
            if (ids.Count == 0 || !ids.Any(seen.Add))
                return total;

            var requests = await db
                .SignatureRequests.IgnoreQueryFilters()
                .Where(request => ids.Contains(request.Id))
                .ToListAsync(ct);
            foreach (var request in requests.Where(request => request.Preparer is not null))
                db.Entry(request).Reference(r => r.Preparer).TargetEntry!.Property(p => p.PtinOrEfin).IsModified = true;

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += requests.Count;
        }
    }
}
