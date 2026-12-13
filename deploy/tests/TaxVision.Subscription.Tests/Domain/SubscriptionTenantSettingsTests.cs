using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Tests.Domain;

public sealed class SubscriptionTenantSettingsTests
{
    [Fact]
    public void Default_settings_allow_add_ons_without_seat_cap()
    {
        var settings = SubscriptionTenantSettings.Default(Guid.NewGuid(), Guid.Empty, DateTime.UtcNow).Value;

        Assert.True(settings.AllowAddons);
        Assert.True(settings.PauseSeatRenewalsWhenBaseSuspended);
        Assert.Null(settings.MaxSeatsAllowed);
    }

    [Fact]
    public void ApplyPatch_rejects_negative_max_seats()
    {
        var settings = SubscriptionTenantSettings.Default(Guid.NewGuid(), Guid.Empty, DateTime.UtcNow).Value;

        var result = settings.ApplyPatch(
            new SubscriptionSettingsPatch(MaxSeatsAllowed: -1),
            Guid.Empty,
            DateTime.UtcNow
        );

        Assert.True(result.IsFailure);
        Assert.Equal("SubscriptionSettings.InvalidMaxSeats", result.Error.Code);
    }

    [Fact]
    public void ApplyPatch_can_clear_max_seats_allowed()
    {
        var settings = SubscriptionTenantSettings.Default(Guid.NewGuid(), Guid.Empty, DateTime.UtcNow).Value;
        settings.ApplyPatch(new SubscriptionSettingsPatch(MaxSeatsAllowed: 10), Guid.Empty, DateTime.UtcNow);

        var result = settings.ApplyPatch(
            new SubscriptionSettingsPatch(ClearMaxSeatsAllowed: true),
            Guid.Empty,
            DateTime.UtcNow
        );

        Assert.True(result.IsSuccess);
        Assert.Null(settings.MaxSeatsAllowed);
    }
}
