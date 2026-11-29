using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Generations.OnboardingReceipt;
using TaxVision.Documents.Infrastructure.Rendering;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>
/// PRC-08: el recibo del alta sale en el idioma del registro en el landing (inglés si no viaja), con el ciclo y el
/// período que cubre el primer pago. Un payload viejo, sin ciclo, conserva su subtítulo genérico.
/// </summary>
public sealed class OnboardingReceiptRenderModelTests
{
    private static readonly DateTime PaidAt = new(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_spanish_signup_gets_spanish_labels_and_the_yearly_period()
    {
        var receipt = Receipt(Payload() with { BillingCycle = "Yearly", Language = "es" });

        Assert.Equal("es", receipt["language"]);
        Assert.Equal("Pago confirmado", Text(receipt)["confirmed"]);
        Assert.Equal("Plan Professional — suscripción de TaxOffix", receipt["planLine"]);
        var detail = (string)receipt["planDetail"];
        Assert.StartsWith("Anual · ", detail);
        Assert.Contains("2027", detail);
    }

    [Fact]
    public void Without_a_language_the_receipt_is_in_english_with_the_monthly_period()
    {
        var receipt = Receipt(Payload() with { BillingCycle = "Monthly" });

        Assert.Equal("en", receipt["language"]);
        Assert.Equal("Payment confirmed", Text(receipt)["confirmed"]);
        Assert.Equal("Professional plan — TaxOffix subscription", receipt["planLine"]);
        var detail = (string)receipt["planDetail"];
        Assert.StartsWith("Monthly · ", detail);
        Assert.Contains("Dec", detail);
    }

    [Fact]
    public void An_old_payload_without_a_cycle_keeps_the_generic_subtitle()
    {
        var receipt = Receipt(Payload());

        Assert.Equal("Office activation · full platform access", receipt["planDetail"]);
    }

    // H6: la línea del plan nombra la marca, no la razón social del emisor.
    [Theory]
    [InlineData("en", "Enterprise plan — TaxOffix subscription")]
    [InlineData("es", "Plan Enterprise — suscripción de TaxOffix")]
    public void The_plan_line_names_the_brand_not_the_legal_name(string language, string planLine)
    {
        var issuer = Issuer() with { Name = "TaxOffix LLC", BrandName = "TaxOffix" };

        var receipt =
            (Dictionary<string, object>)
                OnboardingReceiptRenderModel.Build(
                    Payload() with
                    {
                        PlanName = "Enterprise",
                        Language = language,
                    },
                    issuer,
                    null
                )["receipt"]!;

        Assert.Equal(planLine, receipt["planLine"]);
    }

    [Fact]
    public async Task The_spanish_receipt_renders_in_spanish()
    {
        var data = OnboardingReceiptRenderModel.Build(
            Payload() with
            {
                BillingCycle = "Yearly",
                Language = "es",
            },
            Issuer(),
            null
        );
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync("onboarding.receipt.v1", 1, Guid.NewGuid(), data);

        Assert.True(result.IsSuccess);
        Assert.Contains("lang=\"es\"", result.Value);
        Assert.Contains("Pago confirmado", result.Value);
        Assert.Contains("Total pagado", result.Value);
        Assert.Contains("Anual · ", result.Value);
        Assert.DoesNotContain("Payment confirmed", result.Value);
    }

    private static Dictionary<string, object> Receipt(OnboardingReceiptPayload payload) =>
        (Dictionary<string, object>)OnboardingReceiptRenderModel.Build(payload, Issuer(), null)["receipt"]!;

    private static Dictionary<string, object> Text(Dictionary<string, object> receipt) =>
        (Dictionary<string, object>)receipt["text"];

    private static OnboardingReceiptPayload Payload() =>
        new("Ada", "Lovelace", "ada@example.com", "Professional", 4_900, "USD", PaidAt, "4242", "Visa •••• 4242");

    private static IssuerSnapshot Issuer() =>
        new(
            "TaxOffix",
            "XX-XXXXXXX",
            "1 Market St",
            "San Francisco",
            "CA",
            "94105",
            "US",
            "+1-555-0100",
            "billing@taxoffix.com",
            "https://taxoffix.com",
            null
        );
}
