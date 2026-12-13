using BuildingBlocks.Infrastructure.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Infrastructure.Persistence;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>Un pase: valores que pasaron a la clave actual y los que no se pudieron abrir.</summary>
public sealed record PlatformProviderSecretReEncryptionResult(
    short CurrentKeyVersion,
    long ReEncrypted,
    long Unreadable
);

/// <summary>
/// D-69: pasa a la clave actual las credenciales de los proveedores de cobro (valor y valor anterior) cifradas con otra versión,
/// para poder retirar la anterior. Recorre los campos secretos por lotes (keyset por Id). Cada valor se escribe solo si
/// sigue igual a lo leído: no pisa un cambio hecho en la consola en medio. Sin clave anterior no hace nada. Idempotente.
/// </summary>
public sealed class PlatformProviderSecretReEncryptionStore(
    PaymentAppDbContext db,
    IPlatformProviderSecretCipher cipher,
    IOptions<RotatingSecretProtectionOptions> options
)
{
    /// <param name="onlyProviderId">Solo para pruebas: limita el pase a un proveedor.</param>
    public async Task<PlatformProviderSecretReEncryptionResult> ReEncryptAsync(
        int batchSize,
        Guid? onlyProviderId = null,
        CancellationToken ct = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var current = options.Value.MasterKeyVersion;
        if (!cipher.IsAvailable || string.IsNullOrWhiteSpace(options.Value.PreviousMasterKey))
            return new PlatformProviderSecretReEncryptionResult(current, 0, 0);

        var currentPrefix = $"v{current}.";
        var select =
            $"SELECT TOP ({batchSize}) Id, Value, PreviousValue FROM PlatformPaymentProviderFields "
            + "WHERE IsSecret = 1 AND Id > @after"
            + (onlyProviderId is null ? "" : " AND ProviderId = @provider")
            + " ORDER BY Id";

        long reEncrypted = 0;
        long unreadable = 0;
        var after = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var parameters = new List<SqlParameter> { new("@after", after) };
            if (onlyProviderId is { } providerId)
                parameters.Add(new SqlParameter("@provider", providerId));
            var batch = await db.Database.SqlQueryRaw<FieldRow>(select, [.. parameters]).ToListAsync(ct);
            if (batch.Count == 0)
                return new PlatformProviderSecretReEncryptionResult(current, reEncrypted, unreadable);

            foreach (var row in batch)
            {
                foreach (var (column, stored) in new[] { ("Value", row.Value), ("PreviousValue", row.PreviousValue) })
                {
                    if (stored is null || stored.StartsWith(currentPrefix, StringComparison.Ordinal))
                        continue;
                    if (!cipher.TryUnprotect(stored, out var plaintext))
                    {
                        // Versión sin clave configurada o formato roto: queda como está y se informa.
                        unreadable++;
                        continue;
                    }

                    // Nombre de columna fijo. Sin cancelación a mitad de escritura.
                    reEncrypted += await db.Database.ExecuteSqlRawAsync(
                        $"UPDATE PlatformPaymentProviderFields SET {column} = @fresh WHERE Id = @id AND {column} = @stored",
                        [
                            new SqlParameter("@fresh", cipher.Protect(plaintext)),
                            new SqlParameter("@id", row.Id),
                            new SqlParameter("@stored", stored),
                        ],
                        CancellationToken.None
                    );
                }
            }
            after = batch[^1].Id;
        }
    }

    private sealed class FieldRow
    {
        public int Id { get; init; }
        public string Value { get; init; } = string.Empty;
        public string? PreviousValue { get; init; }
    }
}
