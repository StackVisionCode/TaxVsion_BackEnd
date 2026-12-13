using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.KeyRotation;

/// <summary>
/// F3-01 (D-69): pasa a la clave propia del servicio lo que quedó cifrado con la clave anterior. Lee la columna cruda
/// por Id (todas las oficinas) y solo reescribe lo que abre con la clave anterior; sin ella no cambia nada.
/// </summary>
public sealed class SecretReEncryptionStore(NotificationDbContext db, ISecretReProtector reProtector)
{
    public async Task<long> ReEncryptPushTokensAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        long total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var page = await db
                .Database.SqlQuery<StoredGuidSecret>(
                    $"SELECT TOP ({batchSize}) Id, Token AS Value FROM dbo.PushDeviceTokens WHERE Id > {after} ORDER BY Id"
                )
                .ToListAsync(ct);
            if (page.Count == 0)
                return total;
            after = page[^1].Id;

            foreach (var row in page)
                if (reProtector.TryReProtect(row.Value, out var current))
                    // Solo si nadie lo cambió mientras tanto.
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.PushDeviceTokens SET Token = {current} WHERE Id = {row.Id} AND Token = {row.Value}",
                        ct
                    );
        }
    }

    /// <summary>Solo los campos secretos: el valor vigente y el anterior que se acepta durante la rotación.</summary>
    public async Task<long> ReEncryptEmailAccountSecretsAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        long total = 0;
        var after = 0;
        while (true)
        {
            var page = await db
                .Database.SqlQuery<StoredEmailAccountSecret>(
                    $"SELECT TOP ({batchSize}) Id, Value, PreviousValue FROM dbo.PlatformEmailAccountFields WHERE Id > {after} AND IsSecret = 1 ORDER BY Id"
                )
                .ToListAsync(ct);
            if (page.Count == 0)
                return total;
            after = page[^1].Id;

            foreach (var row in page)
            {
                if (reProtector.TryReProtect(row.Value, out var value))
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.PlatformEmailAccountFields SET Value = {value} WHERE Id = {row.Id} AND Value = {row.Value}",
                        ct
                    );
                if (row.PreviousValue is not null && reProtector.TryReProtect(row.PreviousValue, out var previous))
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.PlatformEmailAccountFields SET PreviousValue = {previous} WHERE Id = {row.Id} AND PreviousValue = {row.PreviousValue}",
                        ct
                    );
            }
        }
    }

    public async Task<long> ReEncryptAppleCallPushKeysAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        long total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var page = await db
                .Database.SqlQuery<StoredGuidSecret>(
                    $"SELECT TOP ({batchSize}) Id, ProtectedKey AS Value FROM dbo.AppleCallPushAccounts WHERE Id > {after} ORDER BY Id"
                )
                .ToListAsync(ct);
            if (page.Count == 0)
                return total;
            after = page[^1].Id;

            foreach (var row in page)
                if (reProtector.TryReProtect(row.Value, out var current))
                    total += await db.Database.ExecuteSqlAsync(
                        $"UPDATE dbo.AppleCallPushAccounts SET ProtectedKey = {current} WHERE Id = {row.Id} AND ProtectedKey = {row.Value}",
                        ct
                    );
        }
    }
}

internal sealed class StoredGuidSecret
{
    public Guid Id { get; init; }
    public string Value { get; init; } = default!;
}

internal sealed class StoredEmailAccountSecret
{
    public int Id { get; init; }
    public string Value { get; init; } = default!;
    public string? PreviousValue { get; init; }
}
