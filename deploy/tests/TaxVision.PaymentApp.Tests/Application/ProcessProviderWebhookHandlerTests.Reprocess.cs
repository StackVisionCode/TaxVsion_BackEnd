using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>
/// Reproceso del operador: corre otra vez el evento guardado (ya verificado al recibirlo) por la misma tubería del
/// webhook. No acepta un cuerpo nuevo ni vuelve a pedir la firma; motivo, idempotencia y auditoría del operador.
/// </summary>
public sealed partial class ProcessProviderWebhookHandlerTests
{
    private const string ReprocessReason = "Provider confirmed the capture; apply it now.";

    [Fact]
    public async Task Operator_reprocesses_the_stored_event_without_checking_the_signature_again()
    {
        var payment = CreateProcessingOnboardingPayment();
        var stored = FailedEvent(PaymentProviderCode.PayPal, "paypal-event-reprocess");
        var provider = ReprocessProvider();
        var bus = new CapturingMessageBus();

        var result = await ReprocessAsync(stored, payment, provider, bus, "reprocess-1");

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(WebhookEventStatus.Applied, stored.Status);
        Assert.Equal(nameof(WebhookEventStatus.Applied), result.Value.Status);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.WebhookReprocessed, audit.Action);
        Assert.Equal(stored.Id.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task Same_key_does_not_reprocess_twice()
    {
        var payment = CreateProcessingOnboardingPayment();
        var stored = FailedEvent(PaymentProviderCode.PayPal, "paypal-event-reprocess");
        var bus = new CapturingMessageBus();

        var first = await ReprocessAsync(stored, payment, ReprocessProvider(), bus, "reprocess-1");
        var secondProvider = ReprocessProvider();
        var second = await ReprocessAsync(stored, payment, secondProvider, bus, "reprocess-1");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(secondProvider.ParseWasCalled);
        OperatorStamps.SingleAudit(bus.Published);
    }

    [Fact]
    public async Task Applied_events_are_not_reprocessed()
    {
        var stored = AppliedEvent(PaymentProviderCode.PayPal, "paypal-event-applied");
        var bus = new CapturingMessageBus();

        var result = await ReprocessAsync(
            stored,
            CreateProcessingOnboardingPayment(),
            ReprocessProvider(),
            bus,
            "reprocess-1"
        );

        Assert.Equal("WebhookEvent.NotReprocessable", result.Error.Code);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Reprocess_needs_a_reason()
    {
        var stored = FailedEvent(PaymentProviderCode.PayPal, "paypal-event-reprocess");
        var provider = ReprocessProvider();
        var bus = new CapturingMessageBus();

        var result = await ReprocessAsync(
            stored,
            CreateProcessingOnboardingPayment(),
            provider,
            bus,
            "reprocess-1",
            reason: "short"
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(WebhookEventStatus.Failed, stored.Status);
        Assert.False(provider.ParseWasCalled);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Unknown_event_is_not_found()
    {
        var result = await ReprocessWebhookEventByOperatorHandler.Handle(
            new ReprocessWebhookEventByOperatorCommand(
                Guid.NewGuid(),
                ReprocessReason,
                null,
                "reprocess-1",
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeWebhookEventRepository(),
            new FakePaymentAdapterFactory(ReprocessProvider()),
            new FakeSaaSPaymentRepository(CreateProcessingOnboardingPayment()),
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakePaymentAppMetrics(),
            new FakePaymentAttemptThrottle(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            NullLogger<WebhookEvent>.Instance,
            CancellationToken.None
        );

        Assert.Equal("WebhookEvent.NotFound", result.Error.Code);
    }

    [Fact]
    public void Reprocess_response_has_no_payload_signature_or_customer_data()
    {
        Assert.Empty(
            PaymentPii.ForbiddenProperties(typeof(WebhookReprocessAdminResponse), "RawPayload", "SignatureHeader")
        );
        Assert.DoesNotContain(
            typeof(WebhookReprocessAdminResponse).GetProperties(),
            p => p.Name.Contains("Payload") || p.Name.Contains("Signature")
        );
    }

    // La verificación falla a propósito: el reproceso nunca la llama.
    private static FakePaymentProvider ReprocessProvider() =>
        new(
            PaymentProviderCode.PayPal,
            new WebhookVerificationResult("ignored", "PAYMENT.CAPTURE.COMPLETED", "{}"),
            new WebhookEventPayload("ORDER-123", PaymentStatus.Succeeded, null, null, null),
            verificationError: new Error("PayPal.WebhookSignature.VerificationFailed", "Too old to verify.")
        );

    private static Task<Result<WebhookReprocessAdminResponse>> ReprocessAsync(
        WebhookEvent stored,
        SaaSPayment payment,
        FakePaymentProvider provider,
        CapturingMessageBus bus,
        string key,
        string reason = ReprocessReason
    ) =>
        ReprocessWebhookEventByOperatorHandler.Handle(
            new ReprocessWebhookEventByOperatorCommand(
                stored.Id,
                reason,
                "TCK-42",
                key,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeWebhookEventRepository(stored),
            new FakePaymentAdapterFactory(provider),
            new FakeSaaSPaymentRepository(payment),
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakePaymentAppMetrics(),
            new FakePaymentAttemptThrottle(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<WebhookEvent>.Instance,
            CancellationToken.None
        );
}
