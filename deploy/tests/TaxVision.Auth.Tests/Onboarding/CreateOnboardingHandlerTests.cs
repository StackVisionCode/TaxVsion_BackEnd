using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;
using TaxVision.Auth.Onboarding.Domain.EmailVerification;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>PayFlow Fase 9 — UoW #1: crea el TenantOnboarding solo si el EmailVerificationChallenge
/// referenciado ya fue verificado para el mismo email.</summary>
public sealed class CreateOnboardingHandlerTests
{
    private FakeTermsVersionRepository Terms { get; } =
        new()
        {
            ById = TermsVersion
                .Publish(
                    TermsKind.TermsOfService,
                    "2026-12-08",
                    Guid.NewGuid(),
                    new string('a', 64),
                    "en-US",
                    Guid.NewGuid(),
                    DateTime.UtcNow.AddDays(-1)
                )
                .Value,
        };

    [Fact]
    public async Task Succeeds_when_the_challenge_was_verified_for_the_same_email()
    {
        var now = DateTime.UtcNow;
        var challenges = new FakeEmailVerificationChallengeRepository
        {
            Challenge = OnboardingTestFactory.VerifiedChallenge("buyer@example.com", now),
        };
        var onboardings = new FakeTenantOnboardingRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateOnboardingHandler.Handle(
            new CreateOnboardingCommand(
                "buyer@example.com",
                "Ada",
                "Lovelace",
                null,
                Guid.NewGuid(),
                challenges.Challenge!.Id,
                TermsAccepted: true,
                TermsVersionId: Terms.ById!.Id,
                AcceptedFromIp: "203.0.113.7"
            ),
            challenges,
            onboardings,
            Terms,
            unitOfWork,
            new FakeOnboardingMetrics(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.NotNull(onboardings.Added);
        Assert.Equal(Terms.ById!.Id, onboardings.Added!.TermsVersionId);
        Assert.Equal("203.0.113.7", onboardings.Added.AcceptedFromIp);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    // PW-24 (D-20): sin aceptar los Términos vigentes no hay alta ni pago.
    [Fact]
    public async Task Fails_when_the_terms_were_not_accepted()
    {
        var now = DateTime.UtcNow;
        var challenges = new FakeEmailVerificationChallengeRepository
        {
            Challenge = OnboardingTestFactory.VerifiedChallenge("buyer@example.com", now),
        };
        var onboardings = new FakeTenantOnboardingRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateOnboardingHandler.Handle(
            new CreateOnboardingCommand(
                "buyer@example.com",
                "Ada",
                "Lovelace",
                null,
                Guid.NewGuid(),
                challenges.Challenge!.Id
            ),
            challenges,
            onboardings,
            Terms,
            unitOfWork,
            new FakeOnboardingMetrics(),
            CancellationToken.None
        );

        Assert.Equal("Onboarding.TermsNotAccepted", result.Error.Code);
        Assert.Null(onboardings.Added);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Fails_when_the_challenge_email_does_not_match()
    {
        var now = DateTime.UtcNow;
        var challenges = new FakeEmailVerificationChallengeRepository
        {
            Challenge = OnboardingTestFactory.VerifiedChallenge("buyer@example.com", now),
        };
        var onboardings = new FakeTenantOnboardingRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateOnboardingHandler.Handle(
            new CreateOnboardingCommand(
                "someone-else@example.com",
                "Ada",
                "Lovelace",
                null,
                Guid.NewGuid(),
                challenges.Challenge!.Id
            ),
            challenges,
            onboardings,
            Terms,
            unitOfWork,
            new FakeOnboardingMetrics(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.ChallengeEmailMismatch", result.Error.Code);
        Assert.Null(onboardings.Added);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Fails_when_the_challenge_was_never_verified()
    {
        var now = DateTime.UtcNow;
        var unverified = EmailVerificationChallenge
            .Create("buyer@example.com", "123456", now, TimeSpan.FromMinutes(10))
            .Value;
        var challenges = new FakeEmailVerificationChallengeRepository { Challenge = unverified };
        var onboardings = new FakeTenantOnboardingRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateOnboardingHandler.Handle(
            new CreateOnboardingCommand("buyer@example.com", "Ada", "Lovelace", null, Guid.NewGuid(), unverified.Id),
            challenges,
            onboardings,
            Terms,
            unitOfWork,
            new FakeOnboardingMetrics(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.EmailNotVerified", result.Error.Code);
        Assert.Null(onboardings.Added);
    }

    [Fact]
    public async Task Fails_when_the_challenge_does_not_exist()
    {
        var challenges = new FakeEmailVerificationChallengeRepository();
        var onboardings = new FakeTenantOnboardingRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateOnboardingHandler.Handle(
            new CreateOnboardingCommand("buyer@example.com", "Ada", "Lovelace", null, Guid.NewGuid(), Guid.NewGuid()),
            challenges,
            onboardings,
            Terms,
            unitOfWork,
            new FakeOnboardingMetrics(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.ChallengeNotFound", result.Error.Code);
    }

    private sealed class FakeTermsVersionRepository : ITermsVersionRepository
    {
        public TermsVersion? ById { get; init; }

        public Task AddAsync(TermsVersion version, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<TermsVersion?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(ById?.Id == id ? ById : null);

        public Task<TermsVersion?> GetByContentFileIdAsync(Guid contentFileId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<TermsVersion?> GetCurrentAsync(
            TermsKind kind,
            string locale,
            DateTime nowUtc,
            CancellationToken ct = default
        ) => throw new NotImplementedException();

        public Task<TermsVersion?> GetAcceptanceBaselineAsync(
            TermsKind kind,
            string locale,
            DateTime nowUtc,
            CancellationToken ct = default
        ) => throw new NotImplementedException();
    }
}
