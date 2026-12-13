using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Tenant.Infrastructure.Persistence;

namespace TaxVision.Tenant.Infrastructure.Security;

/// <summary>Un pase: EFIN que pasaron a la clave actual y los que tienen una versión sin clave configurada.</summary>
public sealed record EfinReEncryptionResult(short CurrentKeyVersion, long ReEncrypted, long Unreadable);

/// <summary>
/// D-69: pasa a la clave actual los EFIN cifrados con otra versión, para poder retirar la anterior. Recorre todos los
/// tenants por lotes (keyset por TenantId). Cada fila se escribe solo si sigue igual a lo leído: no pisa un EFIN
/// cambiado en medio. Sin clave anterior configurada no hace nada. Idempotente.
/// </summary>
public sealed class EfinReEncryptionStore(
    TenantDbContext db,
    IRotatingSecretProtector protector,
    IOptions<RotatingSecretProtectionOptions> options
)
{
    /// <param name="onlyTenantId">Solo para pruebas: limita el pase a un tenant.</param>
    public async Task<EfinReEncryptionResult> ReEncryptAsync(
        int batchSize,
        Guid? onlyTenantId = null,
        CancellationToken ct = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var current = options.Value.MasterKeyVersion;
        if (string.IsNullOrWhiteSpace(options.Value.PreviousMasterKey))
            return new EfinReEncryptionResult(current, 0, 0);

        long reEncrypted = 0;
        long unreadable = 0;
        Guid? after = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var query = db
                .OfficeCompliances.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.Efin != null && c.Efin.KeyVersion != current);
            if (onlyTenantId is { } tenantId)
                query = query.Where(c => c.TenantId == tenantId);
            if (after is { } last)
                query = query.Where(c => c.TenantId.CompareTo(last) > 0);

            var batch = await query
                .OrderBy(c => c.TenantId)
                .Select(c => new
                {
                    c.TenantId,
                    c.Efin!.Ciphertext,
                    c.Efin.Nonce,
                    c.Efin.Tag,
                    c.Efin.KeyVersion,
                })
                .Take(batchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
                return new EfinReEncryptionResult(current, reEncrypted, unreadable);

            foreach (var row in batch)
            {
                RotatingProtectedSecret fresh;
                try
                {
                    fresh = protector.Protect(
                        protector.Unprotect(
                            new RotatingProtectedSecret(row.Ciphertext, row.Nonce, row.Tag, row.KeyVersion)
                        )
                    );
                }
                catch (CryptographicException)
                {
                    // Versión sin clave configurada: queda como está y se informa.
                    unreadable++;
                    continue;
                }

                // Sin cancelación a mitad de escritura: lo leído se termina de guardar.
                reEncrypted += await db.Database.ExecuteSqlAsync(
                    $"""
                    UPDATE OfficeCompliances
                    SET EfinCiphertext = {fresh.Ciphertext}, EfinNonce = {fresh.Nonce}, EfinTag = {fresh.Tag},
                        EfinKeyVersion = {fresh.KeyVersion}
                    WHERE TenantId = {row.TenantId} AND EfinKeyVersion = {row.KeyVersion}
                        AND EfinCiphertext = {row.Ciphertext}
                    """,
                    CancellationToken.None
                );
            }
            after = batch[^1].TenantId;
        }
    }
}
