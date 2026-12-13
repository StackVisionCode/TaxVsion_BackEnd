using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Infrastructure.Persistence;

namespace TaxVision.FinancialInsights.Infrastructure.Security;

/// <summary>
/// IA-08: cifra el historial de correcciones que quedó en claro. Lee la columna sin convertidor y vuelve a guardar
/// solo las filas que no tienen forma de cifrado. Sin protector no hace nada.
/// </summary>
public sealed class FinancialMovementChangeEncryptionStore(FinancialInsightsDbContext db)
{
    public async Task<long> EncryptLegacyAsync(int batchSize, Guid? tenantId = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (!db.EncryptsChangeHistory)
            return 0;

        long total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var rows = await db
                .Database.SqlQuery<StoredChange>(
                    $"SELECT TOP ({batchSize}) Id, OldValue, NewValue, Reason FROM dbo.FinancialMovementChanges WHERE Id > {after} AND ({tenantId} IS NULL OR TenantId = {tenantId}) ORDER BY Id"
                )
                .ToListAsync(ct);
            if (rows.Count == 0)
                return total;
            after = rows[^1].Id;

            var legacy = rows.Where(row => !row.IsEncrypted).Select(row => row.Id).ToList();
            if (legacy.Count == 0)
                continue;

            var changes = await db
                .FinancialMovementChanges.IgnoreQueryFilters()
                .Where(change => legacy.Contains(change.Id))
                .ToListAsync(ct);
            foreach (var change in changes)
            {
                var entry = db.Entry(change);
                entry.Property(c => c.OldValue).IsModified = true;
                entry.Property(c => c.NewValue).IsModified = true;
                entry.Property(c => c.Reason).IsModified = true;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += changes.Count;
        }
    }

    private sealed class StoredChange
    {
        public Guid Id { get; init; }
        public string OldValue { get; init; } = "";
        public string NewValue { get; init; } = "";
        public string? Reason { get; init; }

        // Un valor vacío también se cifra al guardar: vacío cuenta como en claro.
        public bool IsEncrypted =>
            ProtectedTextConverter.LooksEncrypted(OldValue)
            && ProtectedTextConverter.LooksEncrypted(NewValue)
            && (Reason is null || ProtectedTextConverter.LooksEncrypted(Reason));
    }
}
