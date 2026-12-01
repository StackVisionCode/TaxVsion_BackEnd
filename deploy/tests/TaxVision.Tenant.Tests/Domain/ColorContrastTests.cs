using TaxVision.Tenant.Domain.ValueObjects;

namespace TaxVision.Tenant.Tests.Domain;

/// <summary>Contraste WCAG 2.x entre dos colores (el mismo cálculo que el CRM, 04 §4.2).</summary>
public sealed class ColorContrastTests
{
    [Theory]
    [InlineData("#000000", "#FFFFFF", 21.0)]
    [InlineData("#FFFFFF", "#FFFFFF", 1.0)]
    [InlineData("#1E466B", "#FFFFFF", 9.80)]
    [InlineData("#767676", "#FFFFFF", 4.54)]
    public void Known_pairs_match_the_reference_ratio(string foreground, string background, double expected)
    {
        Assert.Equal(expected, ColorContrast.Ratio(foreground, background), precision: 2);
    }

    [Fact]
    public void Low_contrast_primary_is_rejected()
    {
        Assert.False(ColorContrast.MeetsMinimum("#FFE680", "#FFFFFF"));
        Assert.True(ColorContrast.MeetsMinimum("#1E466B", "#FFFFFF"));
    }
}
