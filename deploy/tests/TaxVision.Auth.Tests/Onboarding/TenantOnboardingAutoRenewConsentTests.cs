using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Onboarding;

// D-65 (PW-23): el alta guarda el texto exacto de la casilla de cobro automático, la IP y el navegador.
public sealed class TenantOnboardingAutoRenewConsentTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Keeps_the_consent_shown_when_autopay_was_chosen()
    {
        var onboarding = Create(
            autoRenew: true,
            new AutoRenewConsent("  I authorize TaxOffix to charge my card.  ", "203.0.113.7", "Mozilla/5.0")
        );

        Assert.Equal("I authorize TaxOffix to charge my card.", onboarding.AutoRenewConsent!.Text);
        Assert.Equal("203.0.113.7", onboarding.AutoRenewConsent.IpAddress);
        Assert.Equal("Mozilla/5.0", onboarding.AutoRenewConsent.UserAgent);
    }

    [Fact]
    public void Keeps_no_consent_when_autopay_was_not_chosen()
    {
        var onboarding = Create(autoRenew: false, new AutoRenewConsent("text", "203.0.113.7", "Mozilla/5.0"));

        Assert.Null(onboarding.AutoRenewConsent);
    }

    [Fact]
    public void Cuts_long_values_to_what_the_mandate_can_hold()
    {
        var onboarding = Create(
            autoRenew: true,
            new AutoRenewConsent(new string('a', 5000), new string('1', 100), new string('u', 900))
        );

        Assert.Equal(AutoRenewConsent.MaxTextLength, onboarding.AutoRenewConsent!.Text!.Length);
        Assert.Equal(AutoRenewConsent.MaxIpLength, onboarding.AutoRenewConsent.IpAddress!.Length);
        Assert.Equal(AutoRenewConsent.MaxUserAgentLength, onboarding.AutoRenewConsent.UserAgent!.Length);
    }

    [Fact]
    public void An_empty_text_counts_as_no_consent_text()
    {
        var onboarding = Create(autoRenew: true, new AutoRenewConsent("   ", "203.0.113.7", null));

        Assert.Null(onboarding.AutoRenewConsent!.Text);
        Assert.Equal("203.0.113.7", onboarding.AutoRenewConsent.IpAddress);
    }

    private static TenantOnboarding Create(bool autoRenew, AutoRenewConsent consent) =>
        TenantOnboarding
            .Create(
                "buyer@example.com",
                Now,
                Guid.NewGuid(),
                "Ada",
                "Lovelace",
                null,
                Now,
                autoRenewRequested: autoRenew,
                autoRenewConsent: consent
            )
            .Value;
}
