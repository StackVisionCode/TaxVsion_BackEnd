using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

public sealed class EntitlementValueTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_value_is_not_configured(string? raw)
    {
        var parsed = EntitlementValue.Parse(raw);

        Assert.True(parsed.IsSuccess);
        Assert.Equal(EntitlementValueState.NotConfigured, parsed.Value.State);
        Assert.Null(parsed.Value.Limit);
    }

    [Fact]
    public void Zero_is_zero_not_missing()
    {
        var parsed = EntitlementValue.Parse("0");

        Assert.Equal(EntitlementValueState.Limited, parsed.Value.State);
        Assert.Equal(0, parsed.Value.Limit);
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData(" 1099511627776 ", 1099511627776)]
    public void A_number_is_limited_to_that_number(string raw, long expected)
    {
        var parsed = EntitlementValue.Parse(raw);

        Assert.Equal(EntitlementValueState.Limited, parsed.Value.State);
        Assert.Equal(expected, parsed.Value.Limit);
    }

    [Theory]
    [InlineData("unlimited")]
    [InlineData("UNLIMITED")]
    [InlineData(" Unlimited ")]
    public void The_literal_is_unlimited(string raw)
    {
        Assert.Equal(EntitlementValue.Unlimited, EntitlementValue.Parse(raw).Value);
        Assert.True(EntitlementValue.IsUnlimitedLiteral(raw));
    }

    [Theory]
    [InlineData("True", EntitlementValueState.Enabled)]
    [InlineData("false", EntitlementValueState.Disabled)]
    public void A_flag_is_enabled_or_disabled(string raw, EntitlementValueState expected)
    {
        Assert.Equal(expected, EntitlementValue.Parse(raw).Value.State);
    }

    [Fact]
    public void A_negative_limit_is_rejected()
    {
        Assert.Equal("EntitlementValue.Negative", EntitlementValue.Parse("-1").Error.Code);
        Assert.Equal("EntitlementValue.Negative", EntitlementValue.Limited(-5).Error.Code);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void Text_that_is_not_a_value_is_rejected(string raw)
    {
        Assert.Equal("EntitlementValue.Invalid", EntitlementValue.Parse(raw).Error.Code);
    }

    [Fact]
    public void Two_limits_with_the_same_number_are_equal()
    {
        Assert.Equal(EntitlementValue.Limited(10).Value, EntitlementValue.Parse("10").Value);
        Assert.NotEqual(EntitlementValue.Limited(10).Value, EntitlementValue.Limited(11).Value);
    }
}
