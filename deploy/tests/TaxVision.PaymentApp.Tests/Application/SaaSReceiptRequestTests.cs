using BuildingBlocks.Messaging.DocumentsIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Application.SaaSPayments.IntegrationEvents;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>
/// Todo cobro confirmado de un tenant real pide su recibo, y cuando el PDF está listo queda colgado del
/// pago — que es de donde el historial del Account lo ofrece.
/// </summary>
public sealed class SaaSReceiptRequestTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task A_confirmed_charge_asks_for_its_receipt_with_the_office_name()
    {
        var payment = SucceededPayment(SaaSPaymentType.SeatsPurchaseCharge);
        var bus = new CapturingMessageBus();

        bus.Published.AddRange(await SaaSPaymentEventReplay.DispatchAsync(payment, new FakeTenantRegistry("Acme Tax")));

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Equal(payment.Id, requested.SaaSPaymentId);
        Assert.Equal("Acme Tax", requested.OfficeName);
        Assert.Equal("SeatsPurchaseCharge", requested.PaymentType);
        Assert.Equal(1500, requested.AmountPaidCents);
    }

    // Nunca la referencia completa del proveedor: solo lo justo para reconocerla en el extracto.
    [Fact]
    public async Task The_provider_reference_travels_masked()
    {
        var payment = SucceededPayment(SaaSPaymentType.SubscriptionRenewal);
        var bus = new CapturingMessageBus();

        bus.Published.AddRange(await SaaSPaymentEventReplay.DispatchAsync(payment, new FakeTenantRegistry("Acme Tax")));

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Equal("st_1", requested.ProviderReferenceMask);
    }

    // El pago del onboarding nace sin tenant y ya tiene su propio recibo, pedido por Auth.
    [Fact]
    public async Task An_onboarding_payment_does_not_ask_for_this_receipt()
    {
        var payment = SaaSPayment
            .CreateForOnboarding(
                Guid.NewGuid(),
                IdempotencyKey.Create("onb-x").Value,
                Money.Create(4900, "USD").Value,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                DateTime.UtcNow
            )
            .Value;
        MarkPaid(payment);
        var bus = new CapturingMessageBus();

        bus.Published.AddRange(await SaaSPaymentEventReplay.DispatchAsync(payment));

        Assert.Empty(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
    }

    [Fact]
    public async Task The_generated_receipt_is_attached_to_its_payment()
    {
        var payment = SucceededPayment(SaaSPaymentType.AddOnPurchaseCharge);
        var fileId = Guid.NewGuid();
        var payments = new FakeSaaSPaymentRepository { ById = payment };
        var unitOfWork = new FakeUnitOfWork();

        await SaaSReceiptReadyConsumer.Handle(
            new SaaSReceiptReadyIntegrationEvent
            {
                TenantId = TenantId,
                SaaSPaymentId = payment.Id,
                ReceiptFileId = fileId,
            },
            payments,
            unitOfWork,
            new FakeCorrelationContext(),
            NullLogger<SaaSPayment>.Instance,
            CancellationToken.None
        );

        Assert.Equal(fileId, payment.ReceiptFileId);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    /// <summary>
    /// El pedido de recibo solo sale en el instante del cobro, así que un tropiezo en la cadena dejaba al
    /// tenant sin recibo para siempre. El backfill lo reenvía — y **solo** eso: reaprovisionar asientos o
    /// add-ons ya entregados sería mucho peor que no tener el PDF.
    /// </summary>
    [Fact]
    public async Task Re_requesting_a_receipt_never_re_provisions_what_was_already_bought()
    {
        var payment = SucceededPayment(SaaSPaymentType.SeatsPurchaseCharge);
        var bus = new CapturingMessageBus();

        if (
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                new FakeTenantRegistry("Acme Tax"),
                CancellationToken.None
            ) is
            { } receipt
        )
            bus.Published.Add(receipt);

        Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Empty(bus.Published.OfType<SeatsCheckoutPaidIntegrationEvent>());
    }

    /// <summary>
    /// El recibo tiene que poder decir "3 × $10.53", no solo el total. El desglose viaja en el mismo evento
    /// que ya pide el recibo.
    /// </summary>
    [Fact]
    public async Task The_receipt_request_carries_how_many_units_and_at_what_price()
    {
        var payment = SucceededPayment(SaaSPaymentType.SeatsPurchaseCharge, quantity: 3, unitAmountCents: 500);
        var bus = new CapturingMessageBus();

        if (
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                new FakeTenantRegistry("Acme Tax"),
                CancellationToken.None
            ) is
            { } receipt
        )
            bus.Published.Add(receipt);

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Equal(3, requested.Quantity);
        Assert.Equal(500, requested.UnitAmountCents);
        Assert.Equal(1500, requested.AmountPaidCents);
    }

    // Un cobro sin unidades que contar viaja sin desglose y el recibo muestra solo el total.
    [Fact]
    public async Task A_charge_without_units_travels_without_a_breakdown()
    {
        var payment = SucceededPayment(SaaSPaymentType.PlanChangeCharge);
        var bus = new CapturingMessageBus();

        if (
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                new FakeTenantRegistry("Acme Tax"),
                CancellationToken.None
            ) is
            { } receipt
        )
            bus.Published.Add(receipt);

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Null(requested.Quantity);
        Assert.Null(requested.UnitAmountCents);
    }

    // El "Billed to" sale de la proyección del perfil de la oficina.
    [Fact]
    public async Task The_receipt_request_carries_the_billed_to_of_the_office_profile()
    {
        var payment = SucceededPayment(SaaSPaymentType.SubscriptionRenewal);
        var bus = new CapturingMessageBus();
        var tenants = new FakeTenantRegistry(
            "Acme Tax",
            tenant =>
                tenant.ApplyProfile(1, "Acme Tax LLC", "12-3456789", "1 Main St, Miami, FL 33101", DateTime.UtcNow)
        );

        if (
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                tenants,
                CancellationToken.None
            ) is
            { } receipt
        )
            bus.Published.Add(receipt);

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Equal("Acme Tax", requested.OfficeName);
        Assert.Equal(
            new SaaSBilledToData("Acme Tax LLC", "12-3456789", "1 Main St, Miami, FL 33101"),
            requested.BilledTo
        );
    }

    // Sin ningún dato del perfil viaja null y el recibo muestra solo el nombre de la oficina.
    [Fact]
    public async Task Without_office_profile_data_the_billed_to_travels_null()
    {
        var payment = SucceededPayment(SaaSPaymentType.SubscriptionRenewal);
        var bus = new CapturingMessageBus();
        var tenants = new FakeTenantRegistry(
            "Acme Tax",
            tenant => tenant.ApplyProfile(1, " ", null, "", DateTime.UtcNow)
        );

        if (
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                tenants,
                CancellationToken.None
            ) is
            { } receipt
        )
            bus.Published.Add(receipt);

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Null(requested.BilledTo);
    }

    // Pasar a anual cobra plan, add-ons y asientos en un solo pago: el recibo detalla cada cosa.
    [Fact]
    public async Task A_charge_with_several_items_sends_each_line_for_the_receipt()
    {
        var payment = SaaSPayment
            .Create(
                TenantId,
                IdempotencyKey.Create("key-plan-change-lines").Value,
                Money.Create(1500, "USD").Value,
                SaaSPaymentType.PlanChangeCharge,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        payment.AttachLines([
            SaaSPaymentLine.Create("Enterprise — yearly", 1, 1000).Value,
            SaaSPaymentLine.Create("Extra seats (Standard) — yearly", 2, 250).Value,
        ]);
        MarkPaid(payment);
        var bus = new CapturingMessageBus();

        bus.Published.AddRange(await SaaSPaymentEventReplay.DispatchAsync(payment, new FakeTenantRegistry("Acme Tax")));

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.NotNull(requested.Lines);
        Assert.Collection(
            requested.Lines!,
            plan =>
                Assert.Equal(
                    ("Enterprise — yearly", 1, 1000L),
                    (plan.Description, plan.Quantity, plan.UnitAmountCents)
                ),
            seats =>
                Assert.Equal(
                    ("Extra seats (Standard) — yearly", 2, 250L),
                    (seats.Description, seats.Quantity, seats.UnitAmountCents)
                )
        );
    }

    [Fact]
    public async Task A_discounted_charge_sends_its_discount_and_label_for_the_receipt()
    {
        var payment = SaaSPayment
            .Create(
                TenantId,
                IdempotencyKey.Create("key-discounted-renewal").Value,
                Money.Create(1_200, "USD").Value,
                SaaSPaymentType.SubscriptionRenewal,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow,
                discountAmountCents: 300,
                discountSource: "Code",
                discountLabel: "Promo code SPRI…0420 · 20% off",
                discountTerms: new BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms(
                    "PromoCode",
                    "SPRI…0420",
                    2_000
                )
            )
            .Value;
        MarkPaid(payment);
        var bus = new CapturingMessageBus();

        bus.Published.AddRange(await SaaSPaymentEventReplay.DispatchAsync(payment, new FakeTenantRegistry("Acme Tax")));

        var requested = Assert.Single(bus.Published.OfType<SaaSPaymentSucceededIntegrationEvent>());
        Assert.Equal(1_200, requested.AmountPaidCents);
        Assert.Equal(300, requested.DiscountAmountCents);
        Assert.Equal("Code", requested.DiscountSource);
        Assert.Equal("Promo code SPRI…0420 · 20% off", requested.DiscountLabel);
        Assert.Equal(
            new BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms("PromoCode", "SPRI…0420", 2_000),
            requested.DiscountTerms
        );
    }

    private static SaaSPayment SucceededPayment(
        SaaSPaymentType type,
        int? quantity = null,
        long? unitAmountCents = null
    )
    {
        var payment = SaaSPayment
            .Create(
                TenantId,
                IdempotencyKey.Create($"key-{type}").Value,
                Money.Create(1500, "USD").Value,
                type,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow,
                breakdown: quantity is null || unitAmountCents is null
                    ? null
                    : ChargeBreakdown.Create(quantity.Value, unitAmountCents.Value).Value
            )
            .Value;
        MarkPaid(payment);
        return payment;
    }

    private static void MarkPaid(SaaSPayment payment)
    {
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_test_1").Value,
            "processing",
            providerResponseBody: null,
            Guid.Empty,
            DateTime.UtcNow
        );
        payment.MarkSucceeded(DateTime.UtcNow, Guid.Empty);
    }
}
