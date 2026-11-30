using BuildingBlocks.Results;
using Microsoft.Extensions.Caching.Memory;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Queries;

namespace TaxVision.Campaigns.Infrastructure.Runs;

/// <summary>Vista previa en la memoria de esta instancia durante 60 s; los errores no se guardan.</summary>
public sealed class MemoryAudiencePreviewCache(IMemoryCache cache) : IAudiencePreviewCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public async Task<Result<AudiencePreviewResponse>> GetOrComputeAsync(
        string key,
        Func<Task<Result<AudiencePreviewResponse>>> compute
    )
    {
        if (cache.TryGetValue(key, out AudiencePreviewResponse? cached) && cached is not null)
            return Result.Success(cached);

        var result = await compute();
        if (result.IsSuccess)
            cache.Set(key, result.Value, Lifetime);
        return result;
    }
}
