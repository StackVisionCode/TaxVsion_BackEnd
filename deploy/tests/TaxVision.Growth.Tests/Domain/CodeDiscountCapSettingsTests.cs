using TaxVision.Codes.Domain.Definitions;
using TaxVision.Codes.Domain.ValueObjects;

namespace TaxVision.Growth.Tests.Domain;

/// <summary>Tope de descuento de los códigos (D-38): 50 % y 100 USD de inicio, editable por Finanzas.</summary>
public sealed class CodeDiscountCapSettingsTests
{
    [Fact]
    public void Defaults_are_fifty_percent_and_one_hundred_dollars()
    {
        var cap = CodeDiscountCapSettings.Defaults();

        Assert.Equal(CodeDiscountCapSettings.SingletonId, cap.Id);
        Assert.Equal(5_000, cap.MaxPercentageBasisPoints);
        Assert.Equal(10_000, cap.MaxFixedAmountCents);
        Assert.Equal(Guid.Empty, cap.UpdatedByUserId);
    }

    [Fact]
    public void Only_money_benefits_above_the_cap_exceed_it()
    {
        var cap = CodeDiscountCapSettings.Defaults();

        Assert.False(cap.IsExceededBy(Percent(5_000)));
        Assert.True(cap.IsExceededBy(Percent(5_001)));
        Assert.False(cap.IsExceededBy(Fixed(10_000)));
        Assert.True(cap.IsExceededBy(Fixed(10_001)));
        Assert.False(cap.IsExceededBy(CodeBenefit.CreateGrant(CodeBenefitType.FeatureUnlock, "feature").Value));
    }

    [Theory]
    [InlineData(0, 10_000)]
    [InlineData(10_001, 10_000)]
    [InlineData(5_000, 0)]
    [InlineData(5_000, 10_000_001)]
    public void Update_rejects_values_out_of_range(int basisPoints, long fixedCents)
    {
        var cap = CodeDiscountCapSettings.Defaults();

        var updated = cap.Update(basisPoints, fixedCents, GrowthTestData.ActorId, GrowthTestData.NowUtc);

        Assert.Equal("Codes.DiscountCap.OutOfRange", updated.Error.Code);
        Assert.Equal(5_000, cap.MaxPercentageBasisPoints);
    }

    [Fact]
    public void Update_keeps_who_changed_it_and_when()
    {
        var cap = CodeDiscountCapSettings.Defaults();

        var updated = cap.Update(4_000, 20_000, GrowthTestData.ActorId, GrowthTestData.NowUtc);

        Assert.True(updated.IsSuccess);
        Assert.Equal(4_000, cap.MaxPercentageBasisPoints);
        Assert.Equal(20_000, cap.MaxFixedAmountCents);
        Assert.Equal(GrowthTestData.ActorId, cap.UpdatedByUserId);
        Assert.Equal(GrowthTestData.NowUtc, cap.UpdatedAtUtc);
        Assert.Equal(
            "Codes.DiscountCap.InvalidActor",
            cap.Update(4_000, 20_000, Guid.Empty, GrowthTestData.NowUtc).Error.Code
        );
    }

    private static CodeBenefit Percent(int basisPoints) =>
        CodeBenefit.CreatePercentage(PercentageBasisPoints.Create(basisPoints).Value).Value;

    private static CodeBenefit Fixed(long cents) =>
        CodeBenefit.CreateFixedAmount(Money.Create(cents, "USD").Value).Value;
}
