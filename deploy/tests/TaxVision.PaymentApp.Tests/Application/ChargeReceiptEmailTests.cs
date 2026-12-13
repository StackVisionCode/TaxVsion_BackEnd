using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Todo cobro confirmado pide su correo de recibo, una sola vez y sin repetir los que ya tienen el suyo.</summary>
public sealed class ChargeReceiptEmailTests
{
    [Theory]
    [InlineData(SaaSPaymentType.PlanChangeCharge)]
    [InlineData(SaaSPaymentType.PlanChangeCheckout)]
    [InlineData(SaaSPaymentType.AddOnPurchaseCharge)]
    [InlineData(SaaSPaymentType.AddOnRenewal)]
    [InlineData(SaaSPaymentType.SeatsPurchaseCharge)]
    [InlineData(SaaSPaymentType.SeatRenewal)]
    [InlineData(SaaSPaymentType.SubscriptionRenewalCheckout)]
    [InlineData(SaaSPaymentType.SubscriptionRenewal)]
    public async Task Every_confirmed_charge_asks_for_its_receipt_email(SaaSPaymentType type)
    {
        Assert.True((await ReceiptOf(Paid(type))).EmailReceipt);
    }

    [Fact]
    public async Task A_wallet_top_up_paid_at_checkout_asks_for_its_receipt_email()
    {
        Assert.True((await ReceiptOf(Paid(SaaSPaymentType.WalletTopUp, checkout: true))).EmailReceipt);
    }

    // Wallet ya manda el recibo de la recarga automática.
    [Fact]
    public async Task An_automatic_wallet_top_up_does_not_ask_for_a_second_email()
    {
        Assert.False((await ReceiptOf(Paid(SaaSPaymentType.WalletTopUp))).EmailReceipt);
    }

    // La renovación con la tarjeta guardada ya manda su correo, con la tarjeta.
    [Fact]
    public async Task A_charge_with_its_own_email_does_not_ask_for_a_second_one()
    {
        Assert.False((await ReceiptOf(Paid(SaaSPaymentType.SubscriptionRenewal, ownEmail: true))).EmailReceipt);
    }

    // El job que repone un PDF perdido no vuelve a mandar el correo.
    [Fact]
    public async Task Asking_again_for_a_lost_receipt_does_not_email_again()
    {
        var receipt = await SaaSPaymentResultMessages.ReceiptRequestAsync(
            Paid(SaaSPaymentType.AddOnPurchaseCharge).Snapshot(),
            "corr",
            new FakeTenantRegistry("Acme Tax"),
            CancellationToken.None
        );

        Assert.False(receipt!.EmailReceipt);
    }

    private static async Task<SaaSPaymentSucceededIntegrationEvent> ReceiptOf(SaaSPayment payment) =>
        Assert.Single(
            (
                await SaaSPaymentEventReplay.DispatchAsync(payment, new FakeTenantRegistry("Acme Tax"))
            ).OfType<SaaSPaymentSucceededIntegrationEvent>()
        );

    private static SaaSPayment Paid(SaaSPaymentType type, bool checkout = false, bool ownEmail = false)
    {
        var now = DateTime.UtcNow;
        var payment = SaaSPayment
            .Create(
                Guid.NewGuid(),
                IdempotencyKey.Create($"key-{type}").Value,
                Money.Create(1500, "USD").Value,
                type,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                now
            )
            .Value;
        if (checkout)
            payment.RecordHostedCheckoutSession(
                "cs_test_1",
                ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_test_1").Value,
                "https://checkout.example.com/1",
                now
            );
        else
            payment.MarkProcessing(
                ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_test_1").Value,
                "processing",
                providerResponseBody: null,
                Guid.Empty,
                now
            );
        if (ownEmail)
            payment.KeepOwnReceiptEmail();
        Assert.True(payment.MarkSucceeded(now, Guid.Empty).IsSuccess);
        return payment;
    }
}
