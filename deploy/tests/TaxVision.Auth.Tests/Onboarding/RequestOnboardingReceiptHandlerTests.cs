using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>Re-cableado del recibo de onboarding — el handler mapea el comando al request de Documents,
/// enmascara la referencia del proveedor (últimos 4), fija la Idempotency-Key por OnboardingId y lanza
/// en fallo para que Wolverine reintente.</summary>
public sealed class RequestOnboardingReceiptHandlerTests
{
    private static RequestOnboardingReceiptCommand Command(
        Guid onboardingId,
        string? providerReference,
        long pricePaidCents = 4900,
        string? officeName = null
    ) =>
        new(
            onboardingId,
            "Ada",
            "Lovelace",
            "buyer@example.com",
            "Enterprise",
            pricePaidCents,
            "USD",
            DateTime.UtcNow,
            providerReference,
            "Visa •••• 4242",
            "corr-1",
            officeName
        );

    [Fact]
    public async Task Maps_command_and_masks_provider_reference_to_last_four()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());
        var onboardingId = Guid.NewGuid();

        await RequestOnboardingReceiptHandler.Handle(
            Command(onboardingId, "pi_test_ABCD"),
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.NotNull(client.LastRequest);
        var req = client.LastRequest!;
        Assert.Equal(onboardingId, req.OnboardingId);
        Assert.Equal("Ada", req.PayerFirstName);
        Assert.Equal("Lovelace", req.PayerLastName);
        Assert.Equal("Enterprise", req.PlanName);
        Assert.Equal(4900, req.PricePaidCents);
        Assert.Equal("USD", req.Currency);
        Assert.Equal("ABCD", req.TransactionReferenceMask);
        Assert.Equal("Visa •••• 4242", req.PaymentMethodMasked);
        Assert.Equal($"onb-receipt:{onboardingId:N}", req.IdempotencyKey);
    }

    // PRC-08: el recibo del alta lleva el ciclo (para el período) y el idioma del registro.
    [Fact]
    public async Task Passes_the_cycle_and_the_signup_language_through()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());

        await RequestOnboardingReceiptHandler.Handle(
            Command(Guid.NewGuid(), "pi_test_ABCD") with
            {
                BillingCycle = "Yearly",
                Language = "es",
            },
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("Yearly", client.LastRequest!.BillingCycle);
        Assert.Equal("es", client.LastRequest.Language);
    }

    /// <summary>P7: el recibo del onboarding va en la zona del navegador; Documents cae a UTC rotulado sin ella.</summary>
    // El recibo del alta detalla el precio de lista y cada código: el contador ve bruto, descuentos y neto.
    [Fact]
    public async Task Passes_the_gross_and_each_discount_through()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());

        await RequestOnboardingReceiptHandler.Handle(
            Command(Guid.NewGuid(), "pi_test_ABCD", pricePaidCents: 9_420) with
            {
                GrossAmountCents = 12_900,
                Discounts =
                [
                    new OnboardingReceiptDiscount("Promo code SPRI...0420", 2_580),
                    new OnboardingReceiptDiscount("Gift card GIFT...7F2A", 900),
                ],
            },
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        var request = client.LastRequest!;
        Assert.Equal(12_900, request.GrossAmountCents);
        Assert.Equal(
            [("Promo code SPRI...0420", 2_580L), ("Gift card GIFT...7F2A", 900L)],
            request.Discounts!.Select(discount => (discount.Label, discount.AmountCents))
        );
    }

    [Fact]
    public async Task Passes_the_payer_zone_through()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());

        await RequestOnboardingReceiptHandler.Handle(
            Command(Guid.NewGuid(), "pi_test_ABCD") with
            {
                TimeZoneId = "America/Chicago",
            },
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("America/Chicago", client.LastRequest!.TimeZoneId);
    }

    [Fact]
    public async Task Passes_the_office_name_through_when_it_is_known()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());

        await RequestOnboardingReceiptHandler.Handle(
            Command(Guid.NewGuid(), "pi_test_ABCD", officeName: "Gutierrez Tax Office"),
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal("Gutierrez Tax Office", client.LastRequest!.OfficeName);
    }

    [Fact]
    public async Task Without_an_office_name_the_receipt_falls_back_to_the_payer()
    {
        // El recibo del pago se pide antes del registro: todavía no hay nombre de oficina.
        var client = new FakeReceiptDocumentClient(Result.Success());

        await RequestOnboardingReceiptHandler.Handle(
            Command(Guid.NewGuid(), "pi_test_ABCD"),
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.Null(client.LastRequest!.OfficeName);
    }

    [Fact]
    public async Task Uses_empty_mask_when_there_is_no_provider_reference()
    {
        var client = new FakeReceiptDocumentClient(Result.Success());
        var onboardingId = Guid.NewGuid();

        // Carril $0 (cubierto 100% por código): sin pago, sin referencia, monto 0.
        await RequestOnboardingReceiptHandler.Handle(
            Command(onboardingId, providerReference: null, pricePaidCents: 0),
            client,
            NullLogger<RequestOnboardingReceiptCommand>.Instance,
            CancellationToken.None
        );

        Assert.NotNull(client.LastRequest);
        Assert.Equal(string.Empty, client.LastRequest!.TransactionReferenceMask);
        Assert.Equal(0, client.LastRequest!.PricePaidCents);
    }

    [Fact]
    public async Task Throws_when_documents_request_fails_so_wolverine_retries()
    {
        var client = new FakeReceiptDocumentClient(
            Result.Failure(new Error("ReceiptDocumentClient.RequestFailed", "Could not reach Documents."))
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RequestOnboardingReceiptHandler.Handle(
                Command(Guid.NewGuid(), "pi_test_ABCD"),
                client,
                NullLogger<RequestOnboardingReceiptCommand>.Instance,
                CancellationToken.None
            )
        );
    }
}
