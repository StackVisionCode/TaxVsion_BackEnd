using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Application.Billing.Abstractions;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ChargeSaaSPayment;
using TaxVision.PaymentApp.Application.SaaSPayments.Common;
using TaxVision.PaymentApp.Application.SaaSPayments.IntegrationEvents;
using TaxVision.PaymentApp.Domain.Billing;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>
/// PRC-03: cada línea del recibo dice qué es (nombre comercial), cuántas unidades, su ciclo y el período que cubre.
/// PaymentApp no conoce nombres: los recibe de Subscription y los guarda con el pago, sin códigos internos.
/// </summary>
public sealed class SaaSChargeLineDetailTests
{
    private static readonly DateTime Start = new(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime End = new(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

    // RECEIPT-GAP-02: la renovación del plan solo, sin líneas, igual sale con una línea de plan y su período.
    [Fact]
    public void A_plan_only_renewal_carries_a_plan_line_with_its_period_and_cycle()
    {
        var due = RenewalDue() with { Lines = null, DiscountAmountCents = 500 };

        var payment = SubscriptionRenewalCharge
            .BuildPayment(due, PaymentProviderCode.Stripe, TestPlatform.Settings)
            .Value;

        var line = Assert.Single(payment.Lines);
        Assert.Equal(("Subscription plan", 1, 4_900L + 500), (line.Description, line.Quantity, line.UnitAmountCents));
        Assert.Equal(("Plan", due.TenantSubscriptionId), (line.TargetKind, line.TargetId));
        Assert.Equal((Start, End, "Monthly"), (line.PeriodStartUtc, line.PeriodEndUtc, line.BillingCycle));
        Assert.Equal(500, line.DiscountAmountCents);
        Assert.DoesNotContain("pro", line.Description);
    }

    // H1: los datos del descuento llegan al pago de cada tipo de renovación para el recibo.
    [Fact]
    public async Task Every_renewal_charge_keeps_the_discount_terms()
    {
        var terms = new BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms("PromoCode", "SPRI…0420", 2_000);

        var renewal = SubscriptionRenewalCharge
            .BuildPayment(
                RenewalDue() with
                {
                    Lines = null,
                    DiscountAmountCents = 500,
                    DiscountSource = "Code",
                    DiscountLabel = "Promo",
                    DiscountTerms = terms,
                },
                PaymentProviderCode.Stripe,
                TestPlatform.Settings
            )
            .Value;
        var seat = await SeatChargeOf(SeatDue() with { DiscountTerms = terms });
        var addOn = await ChargeOf(AddOnDue() with { DiscountTerms = terms });

        Assert.Equal(terms, renewal.DiscountTerms);
        Assert.Equal(terms, seat.DiscountTerms);
        Assert.Equal(terms, addOn.DiscountTerms);
    }

    // Las líneas del paquete que llegan sin período toman el de la renovación.
    [Fact]
    public void Bundle_lines_without_a_period_take_the_renewal_period()
    {
        var payment = SubscriptionRenewalCharge
            .BuildPayment(RenewalDue(), PaymentProviderCode.Stripe, TestPlatform.Settings)
            .Value;

        Assert.All(
            payment.Lines,
            line => Assert.Equal((Start, End, "Monthly"), (line.PeriodStartUtc, line.PeriodEndUtc, line.BillingCycle))
        );
    }

    // RECEIPT-GAP-03: la renovación del add-on dice cuál, cuántas unidades y qué período.
    [Fact]
    public async Task An_add_on_renewal_charges_a_line_with_name_quantity_and_period()
    {
        var command = await ChargeOf(
            AddOnDue() with
            {
                AddOnName = "Storage +10 GB",
                Quantity = 3,
                BillingCycle = "Yearly",
            }
        );

        var line = Assert.Single(command.Lines!);
        Assert.Equal(("Storage +10 GB", 3, 1_000L), (line.Description, line.Quantity, line.UnitAmountCents));
        Assert.Equal(("AddOn", "Storage +10 GB", "Yearly"), (line.TargetKind, line.Detail, line.BillingCycle));
        Assert.Equal(
            (Start, End, 600L),
            (line.PeriodStartUtc!.Value, line.PeriodEndUtc!.Value, line.DiscountAmountCents!.Value)
        );
        Assert.Equal("Storage +10 GB", command.ConceptDisplayName);
    }

    // Sin nombre (evento viejo): etiqueta genérica, nunca el código interno.
    [Fact]
    public async Task An_add_on_renewal_without_its_name_never_shows_the_internal_code()
    {
        var command = await ChargeOf(AddOnDue());

        var line = Assert.Single(command.Lines!);
        Assert.Equal(("Add-on", 1, 3_000L), (line.Description, line.Quantity, line.UnitAmountCents));
        Assert.DoesNotContain("storage", line.Description);
        Assert.Null(line.Detail);
    }

    // PRC-03: el cobro de un asiento (compra directa o renovación) dice qué tipo es, su ciclo y su período.
    [Fact]
    public async Task A_seat_charge_carries_a_line_with_its_type_cycle_and_period()
    {
        var command = await SeatChargeOf(SeatDue() with { SeatType = "Standard", BillingCycle = "Monthly" });

        var line = Assert.Single(command.Lines!);
        Assert.Equal(("Standard seat", 1, 1_500L), (line.Description, line.Quantity, line.UnitAmountCents));
        Assert.Equal(("Seat", "Standard", "Monthly"), (line.TargetKind, line.Detail, line.BillingCycle));
        Assert.Equal(
            (Start, End, 300L),
            (line.PeriodStartUtc!.Value, line.PeriodEndUtc!.Value, line.DiscountAmountCents!.Value)
        );
    }

    // Un evento viejo, sin tipo, cobra como antes: sin líneas.
    [Fact]
    public async Task An_old_seat_charge_without_its_type_keeps_no_lines()
    {
        var command = await SeatChargeOf(SeatDue());

        Assert.Null(command.Lines);
    }

    private static async Task<ChargeSaaSPaymentCommand> SeatChargeOf(SeatRenewalDueIntegrationEvent evt)
    {
        var bus = new CapturingMessageBus { Route = _ => Task.FromResult(Result.Success(Guid.NewGuid())) };

        await SeatRenewalDueConsumer.Handle(
            evt,
            bus,
            new NoPreferences(),
            new FakeCorrelationContext(),
            NullLogger<SaaSPayment>.Instance,
            CancellationToken.None
        );
        return Assert.IsType<ChargeSaaSPaymentCommand>(Assert.Single(bus.Invoked).Message);
    }

    // Un asiento de 15.00 con 3.00 de descuento: se cobran 12.00.
    private static SeatRenewalDueIntegrationEvent SeatDue() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            SeatId = Guid.NewGuid(),
            PeriodStartUtc = Start,
            PeriodEndUtc = End,
            IdempotencyKey = $"seat-renewal-{Guid.NewGuid():N}",
            AmountCents = 1_200,
            Currency = "USD",
            DiscountAmountCents = 300,
            DiscountSource = "Code",
            DiscountLabel = "Promo",
        };

    // Lo que trae la línea sobrevive al pago y viaja en el pedido del recibo.
    [Fact]
    public async Task The_receipt_request_carries_the_detail_of_each_line()
    {
        var payment = SaaSPayment
            .Create(
                Guid.NewGuid(),
                IdempotencyKey.Create("key-line-detail").Value,
                Money.Create(2_400, "USD").Value,
                SaaSPaymentType.SubscriptionRenewal,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow,
                discountAmountCents: 600,
                discountSource: "Code",
                discountLabel: "Promo"
            )
            .WithLines([
                new SaaSChargeLine("Enterprise plan", 1, 3_000, "Plan", null, Start, End, "Monthly", "Enterprise", 600),
            ])
            .Value;
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_detail").Value,
            "processing",
            providerResponseBody: null,
            Guid.Empty,
            DateTime.UtcNow
        );
        payment.MarkSucceeded(DateTime.UtcNow, Guid.Empty);

        var requested = Assert.IsType<SaaSPaymentSucceededIntegrationEvent>(
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                new FakeTenantRegistry("Acme Tax"),
                CancellationToken.None
            )
        );

        var line = Assert.Single(requested.Lines!);
        Assert.Equal((Start, End, "Monthly"), (line.PeriodStartUtc, line.PeriodEndUtc, line.BillingCycle));
        Assert.Equal(("Enterprise", 600L), (line.Detail, line.DiscountAmountCents!.Value));
    }

    // PRC-07: el nombre en español del catálogo viaja con la línea; el recibo elige según el idioma de la oficina.
    [Fact]
    public async Task An_add_on_renewal_carries_the_spanish_catalog_name()
    {
        var command = await ChargeOf(AddOnDue() with { AddOnName = "External Drive", AddOnNameEs = "Nube externa" });

        var line = Assert.Single(command.Lines!);
        Assert.Equal(("External Drive", "Nube externa"), (line.Detail, line.DetailEs));
    }

    [Fact]
    public async Task The_spanish_name_survives_the_payment_and_reaches_the_receipt_request()
    {
        var payment = SaaSPayment
            .Create(
                Guid.NewGuid(),
                IdempotencyKey.Create("key-line-detail-es").Value,
                Money.Create(900, "USD").Value,
                SaaSPaymentType.AddOnPurchaseCharge,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                DateTime.UtcNow
            )
            .WithLines([
                new SaaSChargeLine(
                    "External Drive",
                    1,
                    900,
                    "AddOn",
                    null,
                    Start,
                    End,
                    "Monthly",
                    "External Drive",
                    DetailEs: "Nube externa"
                ),
            ])
            .Value;
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_detail_es").Value,
            "processing",
            providerResponseBody: null,
            Guid.Empty,
            DateTime.UtcNow
        );
        payment.MarkSucceeded(DateTime.UtcNow, Guid.Empty);

        var requested = Assert.IsType<SaaSPaymentSucceededIntegrationEvent>(
            await SaaSPaymentResultMessages.ReceiptRequestAsync(
                payment.Snapshot(),
                "corr",
                new FakeTenantRegistry("Acme Tax"),
                CancellationToken.None
            )
        );

        Assert.Equal("Nube externa", Assert.Single(requested.Lines!).DetailEs);
        Assert.Equal("Nube externa", Assert.Single(payment.Lines).DetailEs);
    }

    private static async Task<ChargeSaaSPaymentCommand> ChargeOf(AddOnRenewalDueIntegrationEvent evt)
    {
        var bus = new CapturingMessageBus { Route = _ => Task.FromResult(Result.Success(Guid.NewGuid())) };

        await AddOnRenewalDueConsumer.Handle(
            evt,
            bus,
            new NoPreferences(),
            new FakeCorrelationContext(),
            NullLogger<SaaSPayment>.Instance,
            CancellationToken.None
        );

        return Assert.IsType<ChargeSaaSPaymentCommand>(Assert.Single(bus.Invoked).Message);
    }

    private static SubscriptionRenewalDueIntegrationEvent RenewalDue() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            TenantSubscriptionId = Guid.NewGuid(),
            PlanCode = "pro",
            PeriodStartUtc = Start,
            PeriodEndUtc = End,
            IdempotencyKey = $"subscription-renewal-{Guid.NewGuid():N}",
            AmountCents = 4_900,
            Currency = "USD",
            Lines =
            [
                new SaaSChargeLine("Pro plan", 1, 2_900, "Plan", Guid.NewGuid()),
                new SaaSChargeLine("Standard seat", 2, 1_000, "Seat"),
            ],
        };

    // 3 unidades de 10.00 con 6.00 de descuento: se cobran 24.00.
    private static AddOnRenewalDueIntegrationEvent AddOnDue() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            TenantAddOnId = Guid.NewGuid(),
            AddOnCode = "storage.extra_10gb",
            PeriodStartUtc = Start,
            PeriodEndUtc = End,
            IdempotencyKey = $"addon-renewal-{Guid.NewGuid():N}",
            AmountCents = 2_400,
            Currency = "USD",
            DiscountAmountCents = 600,
            DiscountSource = "Code",
            DiscountLabel = "Promo",
        };

    private sealed class NoPreferences : ITenantBillingPreferenceProjectionRepository
    {
        public Task<TenantBillingPreferenceProjection?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantBillingPreferenceProjection?>(null);

        public Task AddAsync(TenantBillingPreferenceProjection projection, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
