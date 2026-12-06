using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Tests.Domain;

public sealed class WalletPlatformSettingsTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Defaults_cap_each_adjustment_at_500_usd()
    {
        var settings = WalletPlatformSettings.Defaults();

        Assert.Equal(WalletPlatformSettings.SingletonId, settings.Id);
        Assert.Equal(500_000_000, settings.MaxAdjustmentMicros);
    }

    [Theory]
    [InlineData(500_000_000)]
    [InlineData(-500_000_000)]
    [InlineData(1)]
    public void Adjustment_within_the_cap_is_allowed(long deltaMicros)
    {
        Assert.True(WalletPlatformSettings.Defaults().EnsureWithinAdjustmentLimit(deltaMicros).IsSuccess);
    }

    [Theory]
    [InlineData(500_000_001)]
    [InlineData(-500_000_001)]
    [InlineData(long.MinValue)]
    public void Adjustment_above_the_cap_is_rejected(long deltaMicros)
    {
        Assert.Equal(
            WalletPlatformSettingsErrors.AdjustmentAboveLimit,
            WalletPlatformSettings.Defaults().EnsureWithinAdjustmentLimit(deltaMicros).Error
        );
    }

    [Fact]
    public void Update_changes_the_cap_and_records_who()
    {
        var settings = WalletPlatformSettings.Defaults();
        var operatorId = Guid.NewGuid();

        Assert.True(settings.Update(1_000_000_000, operatorId, Now).IsSuccess);

        Assert.Equal(1_000_000_000, settings.MaxAdjustmentMicros);
        Assert.Equal(operatorId, settings.UpdatedByUserId);
        Assert.Equal(Now, settings.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999_999)]
    [InlineData(100_000_000_001)]
    public void Update_out_of_range_is_rejected(long maxMicros)
    {
        var settings = WalletPlatformSettings.Defaults();

        Assert.Equal(WalletPlatformSettingsErrors.OutOfRange, settings.Update(maxMicros, Guid.NewGuid(), Now).Error);
        Assert.Equal(500_000_000, settings.MaxAdjustmentMicros);
    }
}
