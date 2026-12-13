using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>
/// F3-01 (CA-21): cifra los tokens push que quedaron en claro. Recorre la tabla por Id y toma
/// como viejo el valor que no descifra; las filas ya cifradas solo se leen.
/// </summary>
public sealed class PushTokenEncryptionStore(NotificationDbContext db, ISecretProtector protector)
{
    public async Task<long> EncryptLegacyAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (!db.EncryptsPushTokens)
            return 0;

        long total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var page = await db
                .Database.SqlQuery<StoredPushToken>(
                    $"SELECT TOP ({batchSize}) Id, Token FROM dbo.PushDeviceTokens WHERE Id > {after} ORDER BY Id"
                )
                .ToListAsync(ct);
            if (page.Count == 0)
                return total;
            after = page[^1].Id;

            // Solo lo que no descifra y tiene forma de token en claro; un cifrado ajeno no se toca.
            var legacy = page.Where(row =>
                    !protector.TryUnprotect(row.Token, out _, out _) && PushTokenShape.IsLegacyPlain(row.Token)
                )
                .Select(row => row.Id)
                .ToList();
            if (legacy.Count == 0)
                continue;

            var devices = await db
                .PushDeviceTokens.IgnoreQueryFilters()
                .Where(device => legacy.Contains(device.Id))
                .ToListAsync(ct);
            foreach (var device in devices)
                db.Entry(device).Property(d => d.Token).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += devices.Count;
        }
    }
}

internal sealed class StoredPushToken
{
    public Guid Id { get; init; }
    public string Token { get; init; } = default!;
}
