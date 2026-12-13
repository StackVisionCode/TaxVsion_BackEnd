using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Abstractions;

/// <summary>D-63: intentos de código por sesión del alta (Redis, con vencimiento).</summary>
public interface IOnboardingCodeAttemptStore
{
    Task<OnboardingCodeAttempts?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, OnboardingCodeAttempts attempts, TimeSpan ttl, CancellationToken ct = default);
}
