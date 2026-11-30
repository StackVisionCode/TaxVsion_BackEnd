using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.Documents.Application.Generations.SaaSReceipt;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>
/// PRC-07: el recibo de una oficina en español usa el nombre en español del catálogo cuando la línea lo trae; si no, el
/// nombre en inglés. En inglés, siempre el inglés.
/// </summary>
public sealed class SaaSReceiptSpanishNamesTests
{
    [Theory]
    [InlineData("es", "Nube externa", "Nube externa")]
    [InlineData("es", null, "External Drive")]
    [InlineData("en", "Nube externa", "External Drive")]
    public void An_addon_line_uses_the_name_of_the_office_language(string language, string? spanish, string expected)
    {
        var line = new SaaSChargeLine("External Drive", 1, 900, "AddOn", Detail: "External Drive", DetailEs: spanish);

        Assert.Equal(expected, SaaSReceiptLineText.Name(line, language));
    }

    [Theory]
    [InlineData("es", "Empresarial", "Plan Empresarial")]
    [InlineData("es", " ", "Plan Enterprise")]
    [InlineData("en", "Empresarial", "Enterprise plan")]
    public void A_plan_line_uses_the_name_of_the_office_language(string language, string? spanish, string expected)
    {
        var line = new SaaSChargeLine("Enterprise plan", 1, 9_900, "Plan", Detail: "Enterprise", DetailEs: spanish);

        Assert.Equal(expected, SaaSReceiptLineText.Name(line, language));
    }
}
