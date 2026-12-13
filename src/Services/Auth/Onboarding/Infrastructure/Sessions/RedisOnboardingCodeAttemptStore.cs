using BuildingBlocks.Caching;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Infrastructure.Sessions;

public sealed class RedisOnboardingCodeAttemptStore(ICacheService cache) : IOnboardingCodeAttemptStore
{
    public Task<OnboardingCodeAttempts?> GetAsync(string key, CancellationToken ct = default) =>
        cache.GetAsync<OnboardingCodeAttempts>(Key(key), ct);

    public Task SetAsync(string key, OnboardingCodeAttempts attempts, TimeSpan ttl, CancellationToken ct = default) =>
        cache.SetAsync(Key(key), attempts, ttl, ct);

    private static string Key(string sessionTokenHash) => $"auth:onboarding-code-attempts:{sessionTokenHash}";
}
