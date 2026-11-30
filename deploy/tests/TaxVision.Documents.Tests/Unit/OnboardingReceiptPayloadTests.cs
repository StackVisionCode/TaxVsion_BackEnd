using BuildingBlocks.Contracts.Discounts;
using TaxVision.Documents.Application.Generations.OnboardingReceipt;
using TaxVision.Documents.Application.Generations.Receipts;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>El recibo del alta lista cada código que Auth aplicó; sin la lista, el bruto deja una sola fila.</summary>
public sealed class OnboardingReceiptPayloadTests
{
    [Fact]
    public void Each_code_applied_at_signup_is_a_row()
    {
        var payload = Payload() with
        {
            GrossAmountCents = 6_400,
            Discounts =
            [
                new ReceiptDiscount("Referral discount", 500),
                new ReceiptDiscount("Promo code SPRI...0420", 1_000),
            ],
        };

        Assert.Equal(
            [new ReceiptDiscount("Referral discount", 500), new ReceiptDiscount("Promo code SPRI...0420", 1_000)],
            payload.DiscountRows()
        );
    }

    [Fact]
    public void A_gross_without_rows_shows_one_discount_row()
    {
        var payload = Payload() with { GrossAmountCents = 6_400 };

        Assert.Equal([new ReceiptDiscount("Discount", 1_500)], payload.DiscountRows());
    }

    [Fact]
    public void An_old_payload_shows_no_discount()
    {
        Assert.Empty(Payload().DiscountRows());
    }

    // H1: cada código viaja como datos y se lee en el idioma del registro; sin datos, la etiqueta de siempre.
    [Fact]
    public void Codes_with_terms_read_in_the_signup_language()
    {
        var payload = Payload() with
        {
            GrossAmountCents = 7_400,
            Language = "es",
            Discounts =
            [
                new ReceiptDiscount("Referral discount", 500, new(ChargeDiscountTerms.Referral)),
                new ReceiptDiscount("Promo code WELC…2026", 1_000, new(ChargeDiscountTerms.PromoCode, "WELC…2026")),
                new ReceiptDiscount("Gift card GIFT…7F2A", 1_000, new(ChargeDiscountTerms.GiftCard, "GIFT…7F2A")),
                new ReceiptDiscount("Promo code OLD…0001", 0),
            ],
        };

        Assert.Equal(
            [
                "Descuento por referido",
                "Código promocional WELC…2026",
                "Tarjeta de regalo GIFT…7F2A",
                "Promo code OLD…0001",
            ],
            payload.DiscountRows().Select(row => row.Label)
        );
        Assert.Equal(
            ["Referral discount", "Promo code WELC…2026", "Gift card GIFT…7F2A", "Promo code OLD…0001"],
            (payload with { Language = "en" }).DiscountRows().Select(row => row.Label)
        );
    }

    private static OnboardingReceiptPayload Payload() =>
        new(
            "Ada",
            "Lovelace",
            "ada@example.com",
            "Professional",
            4_900,
            "USD",
            new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc),
            "4242",
            null
        );
}
