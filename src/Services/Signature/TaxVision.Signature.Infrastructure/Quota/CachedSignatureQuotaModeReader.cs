using Microsoft.Extensions.Caching.Memory;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Infrastructure.Quota;

/// <summary>
/// El modo vigente de la cuota con caché local de 30 s: cada envío no relee la base. Sin fila, <c>Measure</c>. Un
/// cambio la invalida aquí (evento de dominio); otra réplica la toma al vencer.
/// </summary>
public sealed class CachedSignatureQuotaModeReader(ISignatureQuotaPolicyRepository policies, IMemoryCache cache)
    : ISignatureQuotaModeReader
{
    private const string CacheKey = "signature:quota-policy";
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async Task<SignatureQuotaMode> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out SignatureQuotaMode cached))
            return cached;

        var mode = await policies.GetModeAsync(ct) ?? SignatureQuotaPolicy.CreateDefault(DateTime.UtcNow).Mode;
        cache.Set(CacheKey, mode, Lifetime);
        return mode;
    }

    public void Invalidate() => cache.Remove(CacheKey);
}
