using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>En qué punto quedó un alta cobrada que todavía no tiene su oficina lista.</summary>
public sealed class PaidSignUpStageTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public void A_valid_link_waits_for_the_customer() =>
        Assert.Equal(PaidSignUpStage.WaitingForCustomer, PaidSignUps.LinkSent(Now).PaidStageAt(Now));

    [Fact]
    public void A_link_past_its_date_has_expired_even_before_the_sign_up_does() =>
        Assert.Equal(PaidSignUpStage.LinkExpired, PaidSignUps.LinkSent(Now.AddDays(-30)).PaidStageAt(Now));

    [Fact]
    public void An_expired_paid_sign_up_has_an_expired_link() =>
        Assert.Equal(PaidSignUpStage.LinkExpired, PaidSignUps.Expired(Now).PaidStageAt(Now));

    [Fact]
    public void A_setup_in_progress_or_being_retried_is_setting_up()
    {
        Assert.Equal(PaidSignUpStage.SettingUp, PaidSignUps.SettingUp(Now).PaidStageAt(Now));
        Assert.Equal(PaidSignUpStage.SettingUp, PaidSignUps.Failed(Now).PaidStageAt(Now));
    }

    [Fact]
    public void A_setup_left_to_the_team_needs_review() =>
        Assert.Equal(PaidSignUpStage.NeedsReview, PaidSignUps.InReview(Now).PaidStageAt(Now));

    [Fact]
    public void Unpaid_and_refunded_sign_ups_have_no_stage()
    {
        var refunded = PaidSignUps.Expired(Now);
        Assert.True(refunded.MarkRefunded("Customer never finished.").IsSuccess);

        Assert.Null(refunded.PaidStageAt(Now));
        Assert.Null(OnboardingTestFactory.NewOnboarding(Now).PaidStageAt(Now));
    }
}
