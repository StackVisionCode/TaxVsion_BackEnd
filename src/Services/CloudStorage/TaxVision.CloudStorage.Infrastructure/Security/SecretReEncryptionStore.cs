using BuildingBlocks.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Security;

/// <summary>
/// F3-01 (D-69): re-cifra con la clave actual el refresh token de las conexiones que quedó con la clave anterior.
/// Recorre todas las oficinas por Id; <c>tenantId</c> solo acota la pasada en pruebas.
/// </summary>
public sealed class SecretReEncryptionStore(CloudStorageDbContext db, ISecretReProtector reProtector)
{
    public async Task<long> ReEncryptAsync(int batchSize, Guid? tenantId = null, CancellationToken ct = default)
    {
        var moved = await ReEncryptColumnAsync(
            "TenantCloudConnections",
            "ProtectedRefreshToken",
            batchSize,
            tenantId,
            ct
        );
        // Las apps son de la plataforma: no tienen oficina.
        if (tenantId is null)
            moved += await ReEncryptColumnAsync("DriveProviderApps", "ProtectedClientSecret", batchSize, null, ct);
        return moved;
    }

    private async Task<long> ReEncryptColumnAsync(
        string table,
        string column,
        int batchSize,
        Guid? tenantId,
        CancellationToken ct
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var tenantFilter = tenantId is null ? "" : " AND TenantId = @tenant";
        var select =
            $"SELECT TOP (@take) Id, {column} AS Value FROM dbo.{table} WHERE Id > @last AND {column} IS NOT NULL{tenantFilter} ORDER BY Id";
        var update = $"UPDATE dbo.{table} SET {column} = @value WHERE Id = @id AND {column} = @old";

        long total = 0;
        var lastId = Guid.Empty;
        while (true)
        {
            var parameters = new List<object>
            {
                new SqlParameter("@take", batchSize),
                new SqlParameter("@last", lastId),
            };
            if (tenantId is not null)
                parameters.Add(new SqlParameter("@tenant", tenantId.Value));
            var rows = await db.Database.SqlQueryRaw<EncryptedValueRow>(select, [.. parameters]).ToListAsync(ct);
            if (rows.Count == 0)
                return total;

            foreach (var row in rows)
            {
                if (!reProtector.TryReProtect(row.Value, out var reProtected))
                    continue;
                // Solo si nadie cambió el valor entre la lectura y la escritura.
                total += await db.Database.ExecuteSqlRawAsync(
                    update,
                    [
                        new SqlParameter("@value", reProtected),
                        new SqlParameter("@id", row.Id),
                        new SqlParameter("@old", row.Value),
                    ],
                    ct
                );
            }
            lastId = rows[^1].Id;
        }
    }
}

/// <summary>Fila cruda de una columna cifrada.</summary>
internal sealed class EncryptedValueRow
{
    public Guid Id { get; set; }

    public string Value { get; set; } = "";
}
