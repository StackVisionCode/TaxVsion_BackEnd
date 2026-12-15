using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Admin.Queries;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Onboarding.Admin;

/// <summary>Lo que ve el equipo de plataforma: el cobro, en qué punto quedó y qué se puede hacer.</summary>
public sealed class OnboardingAdminQueriesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task List_brings_the_payment_the_plan_and_the_stage()
    {
        var onboarding = PaidSignUps.Expired(Now);

        var result = await GetOnboardingsAdminHandler.Handle(
            new GetOnboardingsAdminQuery(null, 1, 25, SignUpAdminView.Unfinished),
            new FakeTenantOnboardingRepository { Existing = onboarding },
            new FakePlanCatalogClient("Pro"),
            TimeProvider.System,
            CancellationToken.None
        );

        var row = Assert.Single(result.Value.Items);
        Assert.Equal("Pro", row.PlanName);
        Assert.Equal(PaidSignUpStage.LinkExpired, row.Stage);
        Assert.Equal(Now, row.PaidAtUtc);
        Assert.Equal(12_900, row.AmountPaidCents);
        Assert.Equal("USD", row.Currency);
        Assert.Null(row.TenantId);
    }

    [Fact]
    public async Task Detail_says_what_can_be_done_with_an_expired_paid_sign_up()
    {
        var detail = await DetailAsync(PaidSignUps.Expired(Now));

        Assert.Equal(PaidSignUpStage.LinkExpired, detail.Stage);
        Assert.Equal(
            new OnboardingAdminActions(
                SendRegistrationLink: true,
                RetrySetup: false,
                CorrectSetup: false,
                ForceComplete: false,
                CancelAndRefund: true,
                ResendReceipt: true
            ),
            detail.Actions
        );
    }

    [Fact]
    public async Task Detail_offers_the_setup_actions_when_the_setup_stopped()
    {
        var detail = await DetailAsync(PaidSignUps.InReview(Now));

        Assert.Equal(PaidSignUpStage.NeedsReview, detail.Stage);
        Assert.True(detail.Actions is { RetrySetup: true, CorrectSetup: true, CancelAndRefund: true });
        Assert.False(detail.Actions.SendRegistrationLink);
        Assert.False(detail.Actions.ForceComplete);
    }

    [Fact]
    public async Task Detail_offers_nothing_without_a_payment()
    {
        var detail = await DetailAsync(OnboardingTestFactory.NewOnboarding(Now));

        Assert.Null(detail.Stage);
        Assert.Equal(new OnboardingAdminActions(false, false, false, false, false, false), detail.Actions);
    }

    private static async Task<OnboardingAdminDetailResponse> DetailAsync(TenantOnboarding onboarding)
    {
        var result = await GetOnboardingAdminDetailHandler.Handle(
            new GetOnboardingAdminDetailQuery(onboarding.Id),
            new FakeTenantOnboardingRepository { Existing = onboarding },
            new FakePlanCatalogClient("Pro"),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            TimeProvider.System,
            CancellationToken.None
        );
        return result.Value;
    }
}
