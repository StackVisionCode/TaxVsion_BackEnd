using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// F1-04 (D-74): la política de consentimiento solo se endurece dentro de la ley, la prueba de SMS no se apaga y cada
/// cambio queda con quién, cuándo y por qué.
/// </summary>
public sealed class MarketingConsentPolicyTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Defaults_are_the_legal_hours_with_sms_proof_required()
    {
        var rules = MarketingConsentPolicy.CreateDefault(Now).Rules;

        Assert.Equal(
            (true, new TimeOnly(8, 0), new TimeOnly(21, 0), new TimeOnly(14, 0), new TimeOnly(21, 0)),
            (
                rules.SmsProofRequired,
                rules.SmsWindowOpens,
                rules.SmsWindowCloses,
                rules.FallbackWindowOpens,
                rules.FallbackWindowCloses
            )
        );
    }

    [Theory]
    [InlineData(7, 30, 21, 0)]
    [InlineData(8, 0, 21, 30)]
    public void The_sms_window_cannot_go_outside_eight_to_nine(int oh, int om, int ch, int cm)
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangeSmsWindow(new TimeOnly(oh, om), new TimeOnly(ch, cm), "Wider", Admin, Now);

        Assert.Equal(MarketingConsentPolicyErrors.SmsWindowOutsideLaw, result.Error);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void The_fallback_window_cannot_start_before_two_pm_eastern()
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangeFallbackWindow(new TimeOnly(12, 0), new TimeOnly(20, 0), "Earlier", Admin, Now);

        Assert.Equal(MarketingConsentPolicyErrors.FallbackWindowOutsideLaw, result.Error);
    }

    [Fact]
    public void Sms_proof_cannot_be_turned_off()
    {
        Assert.Equal(
            MarketingConsentPolicyErrors.SmsProofCannotBeDisabled,
            MarketingConsentPolicy.ValidateSmsProofRequired(false).Error
        );
    }

    [Fact]
    public void Tightening_is_recorded_with_who_when_and_why()
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangeSmsWindow(new TimeOnly(9, 0), new TimeOnly(20, 0), "Quieter evenings", Admin, Now);

        Assert.True(result.IsSuccess);
        var change = Assert.Single(policy.Changes);
        Assert.Equal(
            ("SmsWindow", "08:00-21:00", "09:00-20:00", "Quieter evenings", Admin, Now),
            (change.Setting, change.Before, change.After, change.Reason, change.ChangedBy, change.AtUtc)
        );
    }

    [Fact]
    public void A_change_without_a_reason_is_rejected()
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangeSmsWindow(new TimeOnly(9, 0), new TimeOnly(20, 0), " ", Admin, Now);

        Assert.Equal(MarketingConsentPolicyErrors.ReasonRequired, result.Error);
    }

    // D-79: la prueba de consentimiento de una oficina purgada se guarda 5 años por defecto.
    [Fact]
    public void Purged_proof_retention_defaults_to_five_years()
    {
        Assert.Equal(5, MarketingConsentPolicy.CreateDefault(Now).Rules.PurgedProofRetentionYears);
        Assert.Equal(5, MarketingConsentRules.Default.PurgedProofRetentionYears);
    }

    [Fact]
    public void Purged_proof_retention_change_is_recorded()
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangePurgedProofRetention(7, "Longer TCPA window", Admin, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, policy.PurgedProofRetentionYears);
        var change = Assert.Single(policy.Changes);
        Assert.Equal(("PurgedProofRetentionYears", "5", "7"), (change.Setting, change.Before, change.After));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    public void Purged_proof_retention_outside_the_range_is_rejected(int years)
    {
        var policy = MarketingConsentPolicy.CreateDefault(Now);

        var result = policy.ChangePurgedProofRetention(years, "Out of range", Admin, Now);

        Assert.Equal(MarketingConsentPolicyErrors.PurgedProofRetentionOutOfRange, result.Error);
        Assert.Equal(5, policy.PurgedProofRetentionYears);
        Assert.Empty(policy.Changes);
    }
}
