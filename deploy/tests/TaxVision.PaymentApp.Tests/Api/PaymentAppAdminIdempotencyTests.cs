using System.Reflection;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Api.Controllers;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.Application;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Api;

/// <summary>
/// El reembolso conserva su <c>Idempotency-Key</c> opcional: la misma clave nunca reembolsa dos veces. La
/// disponibilidad de métodos es un PUT que fija un valor (idempotente por naturaleza).
/// </summary>
public sealed class PaymentAppAdminIdempotencyTests
{
    [Fact]
    public void Refund_keeps_its_optional_idempotency_key_header()
    {
        var key = typeof(PaymentAppAdminController)
            .GetMethod(nameof(PaymentAppAdminController.Refund))!
            .GetParameters()
            .Single(p => p.GetCustomAttribute<FromHeaderAttribute>()?.Name == "Idempotency-Key");

        Assert.Equal(typeof(string), key.ParameterType);
        Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(key).WriteState);
    }

    [Fact]
    public void Availability_is_a_put_that_sets_a_value()
    {
        Assert.NotNull(
            typeof(PaymentAppAdminController)
                .GetMethod(nameof(PaymentAppAdminController.SetOnboardingPaymentMethodAvailability))!
                .GetCustomAttribute<HttpPutAttribute>()
        );
    }

    [Fact]
    public async Task Same_key_same_body_returns_previous_result()
    {
        var payment = SucceededPayment();
        var provider = new HonoringProvider();
        var actor = Guid.NewGuid();

        var first = await RefundAsync(payment, provider, 1000, "k-1", actor);
        var second = await RefundAsync(payment, provider, 1000, "k-1", actor);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, provider.RefundCalls);
        Assert.Single(payment.Refunds);
    }

    [Fact]
    public async Task Same_key_other_body_does_not_refund_again()
    {
        var payment = SucceededPayment();
        var provider = new HonoringProvider();
        var actor = Guid.NewGuid();

        await RefundAsync(payment, provider, 1000, "k-1", actor);
        await RefundAsync(payment, provider, 2000, "k-1", actor);

        Assert.Equal(1, provider.RefundCalls);
        Assert.Equal(1000, payment.RefundedAmountCents);
    }

    private static Task<Result> RefundAsync(
        SaaSPayment payment,
        HonoringProvider provider,
        long amountCents,
        string key,
        Guid actor
    )
    {
        var payments = new FakeSaaSPaymentRepository { ByIdAnyTenant = payment };
        var adapters = new FakePaymentAdapterFactory(provider);
        return RefundSaaSPaymentHandler.Handle(
            new RefundSaaSPaymentCommand(payment.Id, amountCents, "customer request", actor, key),
            TestRefundExecution.Bus(() => (payments, new FakeUnitOfWork()), adapters),
            adapters,
            new NoAdminThrottle(),
            TestRefundExecution.RefundOptions(null),
            NullLogger<SaaSPayment>.Instance,
            CancellationToken.None
        );
    }

    private static SaaSPayment SucceededPayment()
    {
        var nowUtc = DateTime.UtcNow;
        var payment = SaaSPayment
            .Create(
                Guid.NewGuid(),
                IdempotencyKey.Create($"seat-purchase-{Guid.NewGuid():N}").Value,
                Money.Create(4900, "USD").Value,
                SaaSPaymentType.SeatsPurchaseCharge,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                Guid.Empty,
                nowUtc
            )
            .Value;
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, "pi_paid").Value,
            "processing",
            null,
            Guid.Empty,
            nowUtc
        );
        payment.MarkSucceeded(nowUtc, Guid.Empty);
        return payment;
    }
}
