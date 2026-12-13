using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>D-78: el plazo de la prueba vencida vive en la base, junto a los otros plazos del cierre.</summary>
public sealed class PlatformCommercialSettingsTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_seed_gives_an_expired_trial_30_days()
    {
        var settings = PlatformCommercialSettings.Seed(Now);

        Assert.Equal(30, settings.TrialExpiredClosureDays);
    }

    [Fact]
    public void The_operator_changes_the_trial_window_with_the_other_closure_days()
    {
        var settings = PlatformCommercialSettings.Seed(Now);

        var result = settings.ChangeOfficeClosureWindow(30, 90, 20, Guid.NewGuid(), Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            (30, 90, 20),
            (settings.UnpaidClosureGraceDays, settings.ClosureExportWindowDays, settings.TrialExpiredClosureDays)
        );
    }

    [Theory]
    [InlineData(6)]
    [InlineData(367)]
    public void A_trial_window_without_room_for_the_7_day_notice_is_rejected(int trialDays)
    {
        var settings = PlatformCommercialSettings.Seed(Now);

        var result = settings.ChangeOfficeClosureWindow(30, 90, trialDays, Guid.NewGuid(), Now);

        Assert.True(result.IsFailure);
        Assert.Equal(PlatformCommercialSettings.DefaultTrialExpiredClosureDays, settings.TrialExpiredClosureDays);
    }
}
