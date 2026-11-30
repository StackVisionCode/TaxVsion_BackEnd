using Microsoft.Extensions.Caching.Memory;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Application.Access.Policy;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Access;

/// <summary>
/// El modo vigente del acceso a la app con caché local de 30 s: cada petición no relee la base. Sin fila, <c>Enforce</c>.
/// Un cambio la invalida aquí (evento de dominio); otra réplica la toma al vencer.
/// </summary>
public sealed class CachedMobileAppAccessModeReader(IMobileAppAccessPolicyRepository policies, IMemoryCache cache)
    : IMobileAppAccessModeReader
{
    private const string CacheKey = "mobile:app-access-policy";
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<MobileAppAccessMode> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out MobileAppAccessMode cached))
            return cached;

        var mode = await policies.GetModeAsync(ct) ?? MobileAppAccessPolicy.CreateDefault(DateTime.UtcNow).Mode;
        cache.Set(CacheKey, mode, Lifetime);
        return mode;
    }

    public void Invalidate() => cache.Remove(CacheKey);
}
