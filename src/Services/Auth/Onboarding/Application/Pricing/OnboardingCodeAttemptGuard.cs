using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Pricing;

/// <summary>D-63 (PW-21): cuenta los códigos que no sirvieron por sesión del alta y la bloquea al décimo.</summary>
public sealed class OnboardingCodeAttemptGuard(IOnboardingCodeAttemptStore store, ISecureTokenService tokens)
{
    public static readonly Error Locked = new(
        "Onboarding.CodeAttemptsLocked",
        "Too many codes that didn't work. Try again in 15 minutes."
    );

    public async Task<bool> IsLockedAsync(string rawSessionToken, DateTime nowUtc, CancellationToken ct = default) =>
        (await store.GetAsync(Key(rawSessionToken), ct) ?? OnboardingCodeAttempts.None).IsLocked(nowUtc);

    public async Task RecordFailureAsync(string rawSessionToken, DateTime nowUtc, CancellationToken ct = default)
    {
        var key = Key(rawSessionToken);
        var next = (await store.GetAsync(key, ct) ?? OnboardingCodeAttempts.None).AfterFailure(nowUtc);
        var ttl = next.LockedUntilUtc is { } until ? until - nowUtc : OnboardingCodeAttempts.LockDuration;
        await store.SetAsync(key, next, ttl, ct);
    }

    private string Key(string rawSessionToken) => tokens.Hash(rawSessionToken.Trim()).ToLowerInvariant();
}
