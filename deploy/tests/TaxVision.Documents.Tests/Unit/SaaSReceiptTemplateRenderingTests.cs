using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Generations.SaaSReceipt;
using TaxVision.Documents.Infrastructure.Rendering;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>
/// Renderiza saas.receipt.v1 con el motor Fluid real y la forma de datos exacta que arma
/// ProcessSaaSReceiptGenerationHandler. Lo que importa acá es que el recibo diga qué se compró y en qué
/// cantidad — "3 × $5.00 = $15.00" — y que siga saliendo bien cuando el cobro no tiene unidades que contar.
/// </summary>
public sealed class SaaSReceiptTemplateRenderingTests
{
    private static IReadOnlyDictionary<string, object?> SampleData(
        string quantity = "3",
        string unitPrice = "5.00",
        string logo = "",
        string legalName = "",
        string ein = "",
        string address = ""
    ) =>
        new Dictionary<string, object?>
        {
            ["receipt"] = new Dictionary<string, object>
            {
                ["language"] = "en",
                ["text"] = SaaSReceiptText.Labels("en"),
                ["officeName"] = "CoreTaxPro",
                ["description"] = "Extra seats",
                ["price"] = "15.00",
                ["currency"] = "USD",
                ["paidAt"] = "2026-09-26 00:33 UTC",
                ["transactionReferenceMask"] = "4242",
                ["quantity"] = quantity,
                ["unitPrice"] = unitPrice,
                ["issuer"] = new Dictionary<string, object>
                {
                    ["name"] = "TaxVision Inc.",
                    ["taxId"] = "XX-XXXXXXX",
                    ["addressLine1"] = "1 Market St",
                    ["city"] = "San Francisco",
                    ["state"] = "CA",
                    ["postalCode"] = "94105",
                    ["country"] = "US",
                    ["phone"] = "+1-555-0100",
                    ["email"] = "billing@taxvision.com",
                    ["website"] = "https://taxvision.com",
                    ["logo"] = logo,
                },
                ["billedTo"] = new Dictionary<string, object>
                {
                    ["legalName"] = legalName,
                    ["ein"] = ein,
                    ["address"] = address,
                },
            },
        };

    [Fact]
    public async Task Renders_what_was_bought_how_many_and_at_what_price()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), SampleData());

        Assert.True(result.IsSuccess);
        var html = result.Value;
        Assert.Contains("CoreTaxPro", html);
        Assert.Contains("Extra seats", html);
        Assert.Contains("Unit price", html);
        Assert.Contains(">3</td>", html);
        Assert.Contains("5.00 USD", html);
        Assert.Contains("15.00 USD", html);
    }

    // Pasar a anual cobra plan, add-ons y asientos en un pago: una fila por cada cosa, con su importe.
    [Fact]
    public async Task Renders_one_row_per_charged_item_when_the_charge_has_several()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);
        var data = (Dictionary<string, object?>)SampleData();
        var receipt = (Dictionary<string, object>)data["receipt"]!;
        receipt["description"] = "Switch to yearly billing";
        receipt["price"] = "1,589.00";
        receipt["hasLines"] = true;
        receipt["lines"] = new List<Dictionary<string, object>>
        {
            Line("Enterprise — yearly", "1", "999.00", "999.00"),
            Line("Email — yearly", "1", "290.00", "290.00"),
            Line("Extra seats (Standard) — yearly", "2", "150.00", "300.00"),
        };

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), data);

        Assert.True(result.IsSuccess);
        var html = result.Value;
        Assert.Contains("Enterprise — yearly", html);
        Assert.Contains("Email — yearly", html);
        Assert.Contains("Extra seats (Standard) — yearly", html);
        Assert.Contains(">2</td>", html);
        Assert.Contains("150.00 USD", html);
        Assert.Contains("300.00 USD", html);
        Assert.Contains("1,589.00 USD", html);
    }

    private static Dictionary<string, object> Line(
        string description,
        string quantity,
        string unitPrice,
        string amount
    ) =>
        new()
        {
            ["description"] = description,
            ["quantity"] = quantity,
            ["unitPrice"] = unitPrice,
            ["amount"] = amount,
        };

    // Una prorrata no tiene unidades: la fila cae a 1 × el total, que es lo que de verdad se cobró.
    [Fact]
    public async Task Without_a_breakdown_the_line_falls_back_to_one_times_the_total()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync(
            "saas.receipt.v1",
            1,
            Guid.NewGuid(),
            SampleData(quantity: string.Empty, unitPrice: string.Empty)
        );

        Assert.True(result.IsSuccess);
        var html = result.Value;
        Assert.Contains(">1</td>", html);
        Assert.Contains("15.00 USD", html);
    }

    // El logo ya es la marca: el nombre del emisor al lado solo se pinta si no hay logo.
    [Fact]
    public async Task Header_shows_only_the_logo_when_there_is_one()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync(
            "saas.receipt.v1",
            1,
            Guid.NewGuid(),
            SampleData(logo: "data:image/png;base64,AAAA")
        );

        Assert.True(result.IsSuccess);
        Assert.Contains("src=\"data:image/png;base64,AAAA\"", result.Value);
        Assert.DoesNotContain("<div class=\"wordmark\">", result.Value);
    }

    [Fact]
    public async Task Header_falls_back_to_the_issuer_name_without_a_logo()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), SampleData());

        Assert.True(result.IsSuccess);
        Assert.Contains("<div class=\"wordmark\">TaxVision Inc.</div>", result.Value);
    }

    // Con perfil: el nombre legal manda, la oficina queda como DBA y el EIN y la dirección en líneas propias.
    [Fact]
    public async Task Billed_to_shows_the_legal_name_ein_and_address_with_the_office_as_dba()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync(
            "saas.receipt.v1",
            1,
            Guid.NewGuid(),
            SampleData(
                legalName: "Core Tax Professionals LLC",
                ein: "12-3456789",
                address: "1600 Main St, Suite 2, Miami, FL 33101"
            )
        );

        Assert.True(result.IsSuccess);
        var billedTo = BilledToBlock(result.Value);
        Assert.Contains("<div class=\"name\">Core Tax Professionals LLC</div>", billedTo);
        Assert.Contains("<p>DBA CoreTaxPro</p>", billedTo);
        Assert.Contains("<p>EIN 12-3456789</p>", billedTo);
        Assert.Contains("<p>1600 Main St, Suite 2, Miami, FL 33101</p>", billedTo);
        Assert.Contains("<p class=\"sub\">Office</p>", billedTo);
    }

    // Nombre legal igual al de la oficina: no se repite como DBA.
    [Fact]
    public async Task Billed_to_omits_the_dba_when_the_legal_name_is_the_office_name()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync(
            "saas.receipt.v1",
            1,
            Guid.NewGuid(),
            SampleData(legalName: "CoreTaxPro", ein: "12-3456789")
        );

        Assert.True(result.IsSuccess);
        var billedTo = BilledToBlock(result.Value);
        Assert.Contains("<div class=\"name\">CoreTaxPro</div>", billedTo);
        Assert.DoesNotContain("DBA", billedTo);
        Assert.Contains("<p>EIN 12-3456789</p>", billedTo);
    }

    // Sin perfil: el recibo sale como antes, solo con el nombre de la oficina.
    [Fact]
    public async Task Billed_to_without_a_profile_shows_only_the_office_name()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), SampleData());

        Assert.True(result.IsSuccess);
        var billedTo = BilledToBlock(result.Value);
        Assert.Contains("<div class=\"name\">CoreTaxPro</div>", billedTo);
        Assert.DoesNotContain("DBA", billedTo);
        Assert.DoesNotContain("EIN", billedTo);
        Assert.Single(billedTo.Split("<p").Skip(1));
        Assert.Contains("<p class=\"sub\">Office</p>", billedTo);
    }

    // Solo la columna "Billed to", para no confundirla con el bloque del emisor.
    private static string BilledToBlock(string html)
    {
        var start = html.IndexOf("<h2>Billed to</h2>", StringComparison.Ordinal);
        var end = html.IndexOf("<h2>Issued by</h2>", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return html[start..end];
    }

    [Fact]
    public async Task A_discounted_charge_shows_the_gross_the_discount_and_the_paid_total()
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);
        var data = (Dictionary<string, object?>)SampleData();
        var receipt = (Dictionary<string, object>)data["receipt"]!;
        receipt["price"] = "12.00";
        foreach (
            var (key, value) in TaxVision.Documents.Application.Generations.Receipts.ReceiptRenderData.Totals(
                1_200,
                [new("Promo code SPRI...0420 - 20% off", 300)]
            )
        )
            receipt[key] = value;

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), data);

        Assert.True(result.IsSuccess);
        var html = result.Value;
        Assert.Contains("<span>Subtotal</span><span>15.00 USD</span>", html);
        Assert.Contains("Promo code SPRI...0420 - 20% off", html);
        Assert.Contains("&minus;3.00 USD", html);
        Assert.Contains("<span class=\"g\">12.00 USD</span>", html);
    }

    // H2: una etiqueta larga de descuento nunca queda pegada a su importe.
    [Fact]
    public async Task A_long_discount_label_stays_apart_from_its_amount()
    {
        var html = await RenderAsync(BundlePayload(language: "es"));

        Assert.Matches(@"\.totals \.r \{[^}]*\bgap:\s*\d+px", html);
        Assert.Matches(@"\.totals \.r span:last-child \{[^}]*white-space:\s*nowrap", html);
    }

    private static readonly DateTime YearStart = new(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YearEnd = new(2027, 11, 29, 15, 0, 0, DateTimeKind.Utc);

    // PRC-03: cada línea con nombre comercial, cantidad, ciclo, período, precio unitario y descuento.
    [Fact]
    public async Task An_english_receipt_lists_each_line_with_name_cycle_period_and_discount()
    {
        var html = await RenderAsync(BundlePayload(language: null));

        Assert.Contains("lang=\"en\"", html);
        Assert.Contains("Enterprise plan", html);
        Assert.Contains("Yearly · Nov 29, 2026 – Nov 29, 2027", html);
        Assert.Contains("Discount −99.90 USD", html);
        Assert.Contains("Service account seat", html);
        Assert.Contains(">2</td>", html);
        Assert.Contains("150.00 USD", html);
        Assert.Contains("Monthly · Prorated through Dec 15, 2026", html);
        Assert.Contains("<span class=\"g\">1,229.10 USD</span>", html);
        Assert.DoesNotContain("ServiceAccount", html);
    }

    // PRC-03: con una oficina en español, todo el recibo sale en español, con fechas y moneda en es-US.
    [Fact]
    public async Task A_spanish_receipt_translates_labels_lines_dates_and_money()
    {
        var html = await RenderAsync(BundlePayload(language: "es"));

        Assert.Contains("lang=\"es\"", html);
        Assert.Contains("Recibo de pago", html);
        Assert.Contains("<h2>Facturado a</h2>", html);
        Assert.Contains("Precio unitario", html);
        Assert.Contains("Plan Enterprise", html);
        Assert.Contains("Anual · 29 de noviembre de 2026 – 29 de noviembre de 2027", html);
        Assert.Contains("Descuento −99.90 USD", html);
        Assert.Contains("Asiento de cuenta de servicio", html);
        Assert.Contains("Mensual · Prorrateado hasta el 15 de diciembre de 2026", html);
        Assert.Contains("3 de noviembre de 2026", html);
        Assert.Contains("<span>Total pagado</span><span class=\"g\">1,229.10 USD</span>", html);
        Assert.DoesNotContain("Payment receipt", html);
        Assert.DoesNotContain("Total paid", html);
        Assert.DoesNotContain("ServiceAccount", html);
    }

    // Mensajes en vuelo de antes del cambio: el enum del asiento o el código del add-on nunca llegan al PDF.
    [Fact]
    public async Task Legacy_lines_never_show_an_enum_or_an_internal_code()
    {
        var payload = BundlePayload(language: null) with
        {
            AmountPaidCents = 3_000,
            DiscountAmountCents = null,
            Lines =
            [
                new SaaSChargeLine("ServiceAccount seat", 1, 1_500, "Seat"),
                new SaaSChargeLine("storage.extra_100gb", 1, 1_500, "AddOn"),
            ],
        };

        var html = await RenderAsync(payload);

        Assert.Contains("Service account seat", html);
        Assert.Contains("<div class=\"item-name\">Add-on</div>", html);
        Assert.DoesNotContain("ServiceAccount", html);
        Assert.DoesNotContain("storage.extra_100gb", html);
    }

    // Un cobro sin líneas no repite "subscription" como subtítulo de cualquier cosa (RECEIPT-GAP-09).
    [Fact]
    public async Task A_single_row_receipt_shows_its_own_subtitle()
    {
        var payload = BundlePayload(language: "es") with
        {
            Lines = null,
            DiscountAmountCents = null,
            AmountPaidCents = 5_000,
            Description = "Recarga del monedero",
            SecondaryDescription = "Saldo prepago del monedero",
        };

        var html = await RenderAsync(payload);

        Assert.Contains("Saldo prepago del monedero", html);
        Assert.DoesNotContain("subscription", html, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> RenderAsync(SaaSReceiptPayload payload)
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);
        var data = SaaSReceiptRenderModel.Build(payload, Issuer, brandLogoDataUri: null);

        var result = await renderer.RenderHtmlAsync("saas.receipt.v1", 1, Guid.NewGuid(), data);

        Assert.True(result.IsSuccess);
        // Fluid codifica lo que no es ASCII; se compara el texto que ve el lector.
        return System.Net.WebUtility.HtmlDecode(result.Value);
    }

    private static readonly IssuerSnapshot Issuer = new(
        "TaxOffix Inc.",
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

    // Plan anual con descuento, dos asientos de cuenta de servicio y un add-on prorrateado hasta el 15 de diciembre.
    private static SaaSReceiptPayload BundlePayload(string? language) =>
        new(
            "CoreTaxPro",
            "Subscription renewal",
            122_910,
            "USD",
            new DateTime(2026, 11, 3, 15, 0, 0, DateTimeKind.Utc),
            "4242",
            Lines:
            [
                new SaaSChargeLine(
                    "Enterprise plan",
                    1,
                    99_900,
                    "Plan",
                    null,
                    YearStart,
                    YearEnd,
                    "Yearly",
                    "Enterprise",
                    9_990
                ),
                new SaaSChargeLine(
                    "Service account seat",
                    2,
                    15_000,
                    "Seat",
                    null,
                    YearStart,
                    YearEnd,
                    "Yearly",
                    "ServiceAccount"
                ),
                new SaaSChargeLine(
                    "Storage +10 GB",
                    3,
                    1_000,
                    "AddOn",
                    null,
                    YearStart,
                    new DateTime(2026, 12, 15, 15, 0, 0, DateTimeKind.Utc),
                    "Monthly",
                    "Storage +10 GB"
                ),
            ],
            TimeZoneId: "America/New_York",
            DiscountAmountCents: 9_990,
            DiscountLabel: "Promo code SPRI…0420 · 10% off",
            Language: language
        );
}
