using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Accounts;

/// <summary>
/// Tope diario de automáticos por buzón con caché local de 30 s (SCR-PC). Sin fila de política, 500. Un cambio de la
/// política lo invalida en esta instancia junto con el modo; las demás lo toman al vencer.
/// </summary>
public sealed class CachedAutomatedSendCapReader(ConnectorsDbContext db, IMemoryCache cache) : IAutomatedSendCapReader
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<int> GetDailyCapAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CachedMailboxQuotaModeReader.CapCacheKey, out int cached))
            return cached;

        var stored = await db
            .MailboxQuotaPolicies.AsNoTracking()
            .Where(p => p.Id == MailboxQuotaPolicy.GlobalId)
            .Select(p => (int?)p.AutomatedDailyCap)
            .FirstOrDefaultAsync(ct);
        var cap = stored ?? MailboxQuotaPolicy.DefaultAutomatedDailyCap;
        cache.Set(CachedMailboxQuotaModeReader.CapCacheKey, cap, Lifetime);
        return cap;
    }
}
