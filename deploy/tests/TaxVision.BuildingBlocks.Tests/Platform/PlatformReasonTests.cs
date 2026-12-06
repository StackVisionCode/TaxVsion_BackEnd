using BuildingBlocks.Platform.OperatorAudit;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Platform;

public sealed class PlatformReasonTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   short   ")]
    public void Rejects_short_reason(string? raw)
    {
        var result = PlatformReason.Create(raw);

        Assert.True(result.IsFailure);
        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
    }

    [Fact]
    public void Rejects_long_reason() =>
        Assert.True(PlatformReason.Create(new string('a', PlatformReason.MaxLength + 1)).IsFailure);

    [Fact]
    public void Trims_valid_reason() =>
        Assert.Equal("Customer asked for help", PlatformReason.Create("  Customer asked for help  ").Value.Value);
}
