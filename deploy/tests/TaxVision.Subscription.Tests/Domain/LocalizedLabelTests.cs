using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>F10: textos en/es de catálogo. Los dos idiomas, largo acotado y sin marcado.</summary>
public sealed class LocalizedLabelTests
{
    [Fact]
    public void Both_languages_are_kept_trimmed()
    {
        var label = LocalizedLabel.Create(" Mileage ", "Trips.", "Millaje", "Viajes.").Value;

        Assert.Equal(("Mileage", "Millaje"), (label.EnName, label.EsName));
    }

    [Theory]
    [InlineData("", "d", "n", "d", "Catalog.LabelRequired")]
    [InlineData("n", "d", "n", " ", "Catalog.LabelRequired")]
    [InlineData("<b>n</b>", "d", "n", "d", "Catalog.LabelHasMarkup")]
    public void Invalid_labels_are_rejected(
        string enName,
        string enDescription,
        string esName,
        string esDescription,
        string code
    )
    {
        var result = LocalizedLabel.Create(enName, enDescription, esName, esDescription);

        Assert.Equal(code, result.Error.Code);
    }

    [Fact]
    public void A_name_longer_than_the_limit_is_rejected()
    {
        var result = LocalizedLabel.Create(new string('a', LocalizedLabel.MaxNameLength + 1), "d", "n", "d");

        Assert.Equal("Catalog.LabelTooLong", result.Error.Code);
    }
}
