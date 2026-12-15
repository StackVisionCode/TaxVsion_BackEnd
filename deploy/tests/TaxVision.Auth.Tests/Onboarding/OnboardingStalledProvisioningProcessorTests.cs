using TaxVision.Auth.Onboarding.Application.Sagas.Services;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Domain.ValueObjects;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>Un alta parada sin avisar entra en el mismo camino que un fallo: reintento y, si no, revisión manual.</summary>
public sealed class OnboardingStalledProvisioningProcessorTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task Marks_a_sign_up_whose_confirmation_never_arrived()
    {
        var onboarding = ProvisioningSince(Now - TenantOnboarding.ProvisioningStalledAfter);
        var onboardings = new FakeTenantOnboardingRepository { StalledProvisioning = [onboarding] };
        var unitOfWork = new FakeUnitOfWork();

        var marked = await ProcessorFor(onboardings, unitOfWork).MarkStalledAsync(Now, CancellationToken.None);

        Assert.Equal(1, marked);
        Assert.Equal(Now - TenantOnboarding.ProvisioningStalledAfter, onboardings.LastStalledCutoffUtc);
        Assert.Equal(TenantOnboardingStatus.ProvisioningFailed, onboarding.Status);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Saves_nothing_when_every_setup_is_on_time()
    {
        var unitOfWork = new FakeUnitOfWork();

        var marked = await ProcessorFor(new FakeTenantOnboardingRepository(), unitOfWork)
            .MarkStalledAsync(Now, CancellationToken.None);

        Assert.Equal(0, marked);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    private static OnboardingStalledProvisioningProcessor ProcessorFor(
        FakeTenantOnboardingRepository onboardings,
        FakeUnitOfWork unitOfWork
    ) => new(onboardings, unitOfWork, new FakeOnboardingMetrics());

    private static TenantOnboarding ProvisioningSince(DateTime startedAtUtc)
    {
        var onboarding = OnboardingTestFactory.NewOnboarding(startedAtUtc);
        onboarding.MarkPaymentProcessing(Guid.NewGuid(), "pi_stalled");
        onboarding.MarkPaymentCompleted("pi_stalled", startedAtUtc);
        onboarding.SetRegistrationToken(
            RegistrationTokenHash.Create(new string('a', 64)).Value,
            startedAtUtc.AddHours(72)
        );
        Assert.True(
            onboarding
                .StartProvisioning(
                    "Castillo Tax",
                    "castillotax",
                    Guid.NewGuid(),
                    new string('b', 64),
                    "203.0.113.10",
                    "xunit",
                    startedAtUtc
                )
                .IsSuccess
        );
        return onboarding;
    }
}
