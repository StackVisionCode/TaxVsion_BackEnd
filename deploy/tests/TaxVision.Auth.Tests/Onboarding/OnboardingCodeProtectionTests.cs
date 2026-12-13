using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Pricing;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Onboarding;

// D-63 (PW-21): el código promocional del alta no se guarda en claro y tiene tope de intentos por sesión.
public sealed class OnboardingCodeProtectionTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_reservation_keeps_only_the_fingerprint_of_the_code()
    {
        var onboarding = TenantOnboarding
            .Create("buyer@example.com", Now, Guid.NewGuid(), "Ada", "Lovelace", null, Now)
            .Value;
        onboarding.ApplyOnboardingPricing(
            12_900,
            2_000,
            10_900,
            "USD",
            [
                new OnboardingCodeReservationInput(
                    Guid.NewGuid(),
                    OnboardingBenefitType.Promo,
                    "WELCOME20",
                    2_000,
                    "snap-1",
                    Now.AddHours(24),
                    Guid.NewGuid()
                ),
            ],
            Now
        );

        var reservation = Assert.Single(onboarding.CodeReservations);
        Assert.Equal(OnboardingCodeHash.Of("WELCOME20"), reservation.CodeHash);
        Assert.True(reservation.Matches(" welcome20 "));
        Assert.False(reservation.Matches("WELCOME21"));
        Assert.DoesNotContain("WELCOME20", reservation.CodeHash!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(typeof(OnboardingCodeReservation).GetProperty("Code"));
    }

    [Fact]
    public void Ten_failed_codes_lock_the_session_for_fifteen_minutes()
    {
        var attempts = OnboardingCodeAttempts.None;
        for (var i = 0; i < 9; i++)
            attempts = attempts.AfterFailure(Now);
        Assert.False(attempts.IsLocked(Now));

        attempts = attempts.AfterFailure(Now);

        Assert.True(attempts.IsLocked(Now.AddMinutes(14)));
        Assert.False(attempts.IsLocked(Now.AddMinutes(15)));
        // Al terminar el bloqueo se cuenta de nuevo desde cero.
        Assert.False(attempts.AfterFailure(Now.AddMinutes(15)).IsLocked(Now.AddMinutes(15)));
    }

    [Fact]
    public async Task The_guard_locks_only_the_session_that_failed()
    {
        var guard = new OnboardingCodeAttemptGuard(new InMemoryCodeAttemptStore(), new SecureTokenService());
        for (var i = 0; i < OnboardingCodeAttempts.MaxFailures; i++)
            await guard.RecordFailureAsync("session-a", Now);

        Assert.True(await guard.IsLockedAsync("session-a", Now));
        Assert.False(await guard.IsLockedAsync("session-b", Now));
    }

    private sealed class InMemoryCodeAttemptStore : IOnboardingCodeAttemptStore
    {
        private readonly Dictionary<string, OnboardingCodeAttempts> _items = [];

        public Task<OnboardingCodeAttempts?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(key, out var value) ? value : null);

        public Task SetAsync(string key, OnboardingCodeAttempts attempts, TimeSpan ttl, CancellationToken ct = default)
        {
            _items[key] = attempts;
            return Task.CompletedTask;
        }
    }
}
