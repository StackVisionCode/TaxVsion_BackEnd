using System.Text.Json;
using BuildingBlocks.Contracts.Discounts;
using TaxVision.Documents.Application.Generations.Receipts;
using TaxVision.Documents.Application.Generations.SaaSReceipt;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>El payload viaja serializado en un comando durable: un mensaje de antes del "Billed to" debe
/// seguir deserializando.</summary>
public sealed class SaaSReceiptPayloadTests
{
    [Fact]
    public void A_payload_serialized_before_billed_to_still_deserializes_with_nulls()
    {
        const string legacy = """
            {"OfficeName":"CoreTaxPro","Description":"Subscription renewal","AmountPaidCents":4900,"Currency":"USD",
             "PaidAtUtc":"2026-11-03T12:00:00Z","TransactionReferenceMask":"4242","Quantity":null,
             "UnitAmountCents":null,"SecondaryDescription":null}
            """;

        var payload = JsonSerializer.Deserialize<SaaSReceiptPayload>(legacy);

        Assert.NotNull(payload);
        Assert.Equal("CoreTaxPro", payload.OfficeName);
        Assert.Equal(4900, payload.AmountPaidCents);
        Assert.Null(payload.BilledToLegalName);
        Assert.Null(payload.BilledToEin);
        Assert.Null(payload.BilledToAddress);
    }

    [Fact]
    public void Billed_to_survives_a_round_trip()
    {
        var payload = new SaaSReceiptPayload(
            "CoreTaxPro",
            "Subscription renewal",
            4900,
            "USD",
            new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc),
            "4242",
            BilledToLegalName: "Core Tax Professionals LLC",
            BilledToEin: "12-3456789",
            BilledToAddress: "1600 Main St, Miami, FL 33101"
        );

        var copy = JsonSerializer.Deserialize<SaaSReceiptPayload>(JsonSerializer.Serialize(payload));

        Assert.Equal(payload, copy);
    }

    [Fact]
    public void The_discount_of_the_charge_is_one_row_with_its_label()
    {
        var payload = Payload(1_200) with
        {
            DiscountAmountCents = 300,
            DiscountLabel = "Promo code SPRI...0420 · 20% off",
        };

        var row = Assert.Single(payload.DiscountRows());

        Assert.Equal(new ReceiptDiscount("Promo code SPRI...0420 · 20% off", 300), row);
    }

    [Fact]
    public void A_discount_without_label_reads_discount()
    {
        var payload = Payload(1_200) with { DiscountAmountCents = 300 };

        Assert.Equal("Discount", Assert.Single(payload.DiscountRows()).Label);
    }

    // Cobros de antes: sus líneas ya suman lo pagado, así que el descuento no se vuelve a restar.
    [Fact]
    public void Old_lines_that_add_up_to_the_paid_amount_show_no_discount()
    {
        var payload = Payload(1_200) with
        {
            DiscountAmountCents = 300,
            Lines = [new BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine("Seats", 2, 600)],
        };

        Assert.Empty(payload.DiscountRows());
    }

    // H1: el descuento viaja como datos y la frase sale en el idioma del recibo.
    [Theory]
    [InlineData("es", "Código promocional SPRI…0420 · 20 % de descuento")]
    [InlineData("en", "Promo code SPRI…0420 · 20% off")]
    [InlineData(null, "Promo code SPRI…0420 · 20% off")]
    public void A_discount_with_terms_reads_in_the_receipt_language(string? language, string label)
    {
        var payload = Payload(1_200) with
        {
            DiscountAmountCents = 300,
            DiscountLabel = "Promo code SPRI…0420 · 20% off",
            DiscountTerms = new ChargeDiscountTerms(ChargeDiscountTerms.PromoCode, "SPRI…0420", 2_000),
            Language = language,
        };

        Assert.Equal(label, Assert.Single(payload.DiscountRows()).Label);
    }

    [Theory]
    [InlineData(ChargeDiscountTerms.GiftCard, "GIFT…7F2A", null, null, "Tarjeta de regalo GIFT…7F2A")]
    [InlineData(ChargeDiscountTerms.Referral, null, null, null, "Descuento por referido")]
    [InlineData(ChargeDiscountTerms.Discount, null, 1_250, null, "Descuento del 12.5 %")]
    [InlineData(ChargeDiscountTerms.Discount, null, null, 500L, "Descuento de $5.00")]
    [InlineData(
        ChargeDiscountTerms.PromoCode,
        "SPRI…0420",
        null,
        500L,
        "Código promocional SPRI…0420 · $5.00 de descuento"
    )]
    [InlineData(ChargeDiscountTerms.PromoCode, null, null, null, "Código promocional")]
    public void Every_kind_of_discount_reads_in_spanish(
        string kind,
        string? code,
        int? percent,
        long? amount,
        string label
    )
    {
        var payload = Payload(1_200) with
        {
            DiscountAmountCents = 300,
            DiscountTerms = new ChargeDiscountTerms(kind, code, percent, amount, amount is null ? null : "USD"),
            Language = "es",
        };

        Assert.Equal(label, Assert.Single(payload.DiscountRows()).Label);
    }

    // Mensajes viejos sin datos: la etiqueta en inglés queda de respaldo.
    [Fact]
    public void An_old_message_without_terms_keeps_its_english_label()
    {
        var payload = Payload(1_200) with
        {
            DiscountAmountCents = 300,
            DiscountLabel = "Promo code SPRI…0420 · 20% off",
            Language = "es",
        };

        Assert.Equal("Promo code SPRI…0420 · 20% off", Assert.Single(payload.DiscountRows()).Label);
    }

    private static SaaSReceiptPayload Payload(long paidCents) =>
        new(
            "CoreTaxPro",
            "Extra seats",
            paidCents,
            "USD",
            new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc),
            "4242"
        );
}
