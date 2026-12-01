using Microsoft.Extensions.Caching.Memory;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Accounts.QuotaPolicy;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Infrastructure.Accounts;

/// <summary>
/// El modo vigente del tope con caché local de 30 s: cada alta de buzón no relee la base. Sin fila, <c>Enforce</c>. Un
/// cambio la invalida aquí (evento de dominio); otra réplica la toma al vencer.
/// </summary>
public sealed class CachedMailboxQuotaModeReader(IMailboxQuotaPolicyRepository policies, IMemoryCache cache)
    : IMailboxQuotaModeReader
{
    private const string CacheKey = "connectors:mailbox-quota-policy";

    /// <summary>Clave del tope diario de automáticos (<see cref="CachedAutomatedSendCapReader"/>); se invalida junto.</summary>
    public const string CapCacheKey = "connectors:automated-daily-cap";
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<MailboxCapacityMode> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out MailboxCapacityMode cached))
            return cached;

        var mode = await policies.GetModeAsync(ct) ?? MailboxQuotaPolicy.CreateDefault(DateTime.UtcNow).Mode;
        cache.Set(CacheKey, mode, Lifetime);
        return mode;
    }

    public void Invalidate()
    {
        cache.Remove(CacheKey);
        cache.Remove(CapCacheKey);
    }
}
