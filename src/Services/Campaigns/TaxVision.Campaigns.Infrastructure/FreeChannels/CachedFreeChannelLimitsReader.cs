using Microsoft.Extensions.Caching.Memory;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Infrastructure.FreeChannels;

/// <summary>
/// La política vigente con caché local de 30 s: cada apertura no relee la base. Sin fila, los valores aprobados. Un
/// cambio la invalida aquí (evento de dominio); otra réplica la toma al vencer.
/// </summary>
public sealed class CachedFreeChannelLimitsReader(IFreeChannelPolicyRepository policies, IMemoryCache cache)
    : IFreeChannelLimitsReader
{
    private const string CacheKey = "campaigns:free-channel-policy";
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<FreeChannelLimits> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out FreeChannelLimits? cached) && cached is not null)
            return cached;

        var limits = await policies.GetLimitsAsync(ct) ?? FreeChannelPolicy.CreateDefault(DateTime.UtcNow).Limits;
        cache.Set(CacheKey, limits, Lifetime);
        return limits;
    }

    public void Invalidate() => cache.Remove(CacheKey);
}
