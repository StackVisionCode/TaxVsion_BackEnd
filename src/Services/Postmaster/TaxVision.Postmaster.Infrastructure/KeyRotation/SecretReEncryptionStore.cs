using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.KeyRotation;

/// <summary>
/// F3-01 (D-69): pasa a la clave propia de Postmaster la contraseña SMTP y la llave de SMTP2GO que quedaron con la
/// clave anterior. Lee las columnas crudas por Id y solo reescribe lo que abre con la clave anterior.
/// </summary>
public sealed class SecretReEncryptionStore(PostmasterDbContext db, ISecretReProtector reProtector)
{
    public async Task<long> ReEncryptSystemEmailProviderSecretsAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        long total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var page = await db
                .Database.SqlQuery<StoredProviderSecrets>(
                    $"SELECT TOP ({batchSize}) Id, PasswordCipher, ActivityApiKeyCipher FROM dbo.SystemEmailProviders WHERE Id > {after} ORDER BY Id"
                )
                .ToListAsync(ct);
            if (page.Count == 0)
                return total;
            after = page[^1].Id;

            foreach (var row in page)
            {
                // Solo si nadie lo cambió mientras tanto.
                if (row.PasswordCipher is not null && reProtector.TryReProtect(row.PasswordCipher, out var password))
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.SystemEmailProviders SET PasswordCipher = {password} WHERE Id = {row.Id} AND PasswordCipher = {row.PasswordCipher}",
                        ct
                    );
                if (
                    row.ActivityApiKeyCipher is not null
                    && reProtector.TryReProtect(row.ActivityApiKeyCipher, out var apiKey)
                )
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.SystemEmailProviders SET ActivityApiKeyCipher = {apiKey} WHERE Id = {row.Id} AND ActivityApiKeyCipher = {row.ActivityApiKeyCipher}",
                        ct
                    );
            }
        }
    }
}

internal sealed class StoredProviderSecrets
{
    public Guid Id { get; init; }
    public string? PasswordCipher { get; init; }
    public string? ActivityApiKeyCipher { get; init; }
}
