using BuildingBlocks.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Inventory.Infrastructure.Persistence;

namespace TaxVision.Inventory.Infrastructure.Security;

/// <summary>
/// F3-01 (D-70): cifra con la clave actual los Tax ID de proveedores que quedaron en claro o con una clave anterior.
/// Por lotes; se detiene si un lote no avanza.
/// </summary>
public sealed class SupplierTaxIdEncryptionStore(
    InventoryDbContext db,
    IOptions<RotatingSecretProtectionOptions> options
)
{
    // onlyTenantId: el job pasa null (todas las oficinas); las pruebas acotan a la suya.
    public async Task<long> EncryptPendingAsync(
        int batchSize,
        CancellationToken ct = default,
        Guid? onlyTenantId = null
    )
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        var current = SupplierTaxIdConverter.VersionPrefix(options.Value.MasterKeyVersion) + "%";
        long total = 0;
        var seen = new HashSet<Guid>();
        while (true)
        {
            var ids = await (
                onlyTenantId is { } tenantId
                    ? db.Database.SqlQuery<Guid>(
                        $"SELECT TOP ({batchSize}) Id AS Value FROM dbo.Suppliers WHERE TaxId IS NOT NULL AND TaxId NOT LIKE {current} AND TenantId = {tenantId} ORDER BY Id"
                    )
                    : db.Database.SqlQuery<Guid>(
                        $"SELECT TOP ({batchSize}) Id AS Value FROM dbo.Suppliers WHERE TaxId IS NOT NULL AND TaxId NOT LIKE {current} ORDER BY Id"
                    )
            ).ToListAsync(ct);
            if (ids.Count == 0 || !ids.Any(seen.Add))
                return total;

            var suppliers = await db.Suppliers.IgnoreQueryFilters().Where(s => ids.Contains(s.Id)).ToListAsync(ct);
            foreach (var supplier in suppliers)
                db.Entry(supplier).Property(s => s.TaxId).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += suppliers.Count;
        }
    }
}
