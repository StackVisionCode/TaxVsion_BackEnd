using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Onboarding;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>PW-24 (D-20): el alta guarda los Términos aceptados (versión, IP y fecha) antes de cobrar.</summary>
public sealed class OnboardingTermsBeforePaymentIntegrationTests : IAsyncLifetime
{
    private AuthTestDatabase _database = null!;

    public async Task InitializeAsync() => _database = await AuthTestDatabase.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task The_terms_are_stored_with_version_ip_and_date_before_the_payment()
    {
        var now = DateTime.UtcNow;
        var challenge = OnboardingTestFactory.VerifiedChallenge("buyer@example.com", now);
        var terms = TermsVersion
            .Publish(
                TermsKind.TermsOfService,
                "2026-12-08",
                Guid.NewGuid(),
                new string('a', 64),
                "en-US",
                Guid.NewGuid(),
                now.AddMinutes(-5)
            )
            .Value;
        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.EmailVerificationChallenges.Add(challenge);
            db.TermsVersions.Add(terms);
            await db.SaveChangesAsync();
        }

        Guid onboardingId;
        await using (var db = _database.NewContext(Guid.Empty))
        {
            var result = await CreateOnboardingHandler.Handle(
                new CreateOnboardingCommand(
                    "buyer@example.com",
                    "Ada",
                    "Lovelace",
                    null,
                    Guid.NewGuid(),
                    challenge.Id,
                    TermsAccepted: true,
                    TermsVersionId: terms.Id,
                    AcceptedFromIp: "203.0.113.7",
                    UserAgent: "Mozilla/5.0"
                ),
                new EmailVerificationChallengeRepository(db),
                new TenantOnboardingRepository(db),
                new TermsVersionRepository(db),
                db,
                new FakeOnboardingMetrics(),
                CancellationToken.None
            );
            Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
            onboardingId = result.Value.OnboardingId;
        }

        await using (var db = _database.NewContext(Guid.Empty))
        {
            var stored = await db.TenantOnboardings.AsNoTracking().SingleAsync(o => o.Id == onboardingId);
            Assert.Equal(TenantOnboardingStatus.PendingPayment, stored.Status);
            Assert.Null(stored.PaymentCompletedAtUtc);
            Assert.Equal(terms.Id, stored.TermsVersionId);
            Assert.Equal(terms.ContentHash, stored.TermsContentHash);
            Assert.NotNull(stored.TermsAcceptedAtUtc);
            Assert.Equal("203.0.113.7", stored.AcceptedFromIp);
        }
    }
}
