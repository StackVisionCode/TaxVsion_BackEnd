using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Tests.Domain;

public sealed class WebhookEventTests
{
    [Fact]
    public void Receive_with_an_empty_provider_event_id_fails()
    {
        var result = WebhookEvent.Receive(
            PaymentProviderCode.Stripe,
            "  ",
            "payment_intent.succeeded",
            "{}",
            "sig",
            DateTime.UtcNow
        );

        Assert.True(result.IsFailure);
        Assert.Equal("WebhookEvent.InvalidProviderEventId", result.Error.Code);
    }

    // F2-03 (CP-12, D-41): un aviso aplicado guarda solo lo necesario; el cuerpo crudo (datos del pagador) se borra.
    [Fact]
    public void An_applied_event_can_drop_its_raw_payload()
    {
        var webhookEvent = CreateReceivedEvent();
        webhookEvent.MarkProcessing(DateTime.UtcNow);
        webhookEvent.MarkApplied(null, DateTime.UtcNow);

        var result = webhookEvent.RedactPayload();

        Assert.True(result.IsSuccess);
        Assert.Equal(WebhookEvent.RedactedPayload, webhookEvent.RawPayload);
        Assert.Equal(string.Empty, webhookEvent.SignatureHeader);
        Assert.Equal(WebhookEventStatus.Applied, webhookEvent.Status);
    }

    // Un aviso que el operador todavía puede reprocesar o revisar conserva su cuerpo.
    [Fact]
    public void A_failed_or_in_review_event_keeps_its_raw_payload()
    {
        var failed = CreateReceivedEvent();
        failed.MarkProcessing(DateTime.UtcNow);
        failed.MarkFailed("boom", DateTime.UtcNow);
        var review = CreateReceivedEvent();
        review.MarkProcessing(DateTime.UtcNow);
        review.MarkNeedsReview(null, "check", DateTime.UtcNow);

        Assert.True(failed.RedactPayload().IsFailure);
        Assert.True(review.RedactPayload().IsFailure);
        Assert.NotEqual(WebhookEvent.RedactedPayload, failed.RawPayload);
        Assert.NotEqual(WebhookEvent.RedactedPayload, review.RawPayload);
    }

    [Fact]
    public void MarkNeedsReview_FromProcessing_IsTerminal()
    {
        var webhookEvent = CreateReceivedEvent();
        var paymentId = Guid.NewGuid();
        webhookEvent.MarkProcessing(DateTime.UtcNow);

        var result = webhookEvent.MarkNeedsReview(paymentId, "SaaSPayment.InvalidTransition", DateTime.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.Equal(WebhookEventStatus.NeedsReview, webhookEvent.Status);
        Assert.Equal(paymentId, webhookEvent.RelatedSaaSPaymentId);
        Assert.Equal("SaaSPayment.InvalidTransition", webhookEvent.ProcessingError);
        Assert.True(webhookEvent.IsTerminal);
        // Una nueva entrega del provider no lo reprocesa.
        Assert.True(webhookEvent.MarkReprocessing(DateTime.UtcNow).IsFailure);
    }

    [Fact]
    public void MarkNeedsReview_outside_Processing_fails()
    {
        var webhookEvent = CreateReceivedEvent();

        var result = webhookEvent.MarkNeedsReview(Guid.NewGuid(), "WebhookEvent.AmountMismatch", DateTime.UtcNow);

        Assert.True(result.IsFailure);
        Assert.Equal(WebhookEventStatus.Received, webhookEvent.Status);
    }

    [Fact]
    public void Receive_starts_in_Received_status()
    {
        var webhookEvent = CreateReceivedEvent();

        Assert.Equal(WebhookEventStatus.Received, webhookEvent.Status);
    }

    [Fact]
    public void MarkProcessing_then_MarkApplied_reaches_Applied_with_the_related_payment()
    {
        var webhookEvent = CreateReceivedEvent();
        var relatedPaymentId = Guid.NewGuid();

        var processing = webhookEvent.MarkProcessing(DateTime.UtcNow);
        var applied = webhookEvent.MarkApplied(relatedPaymentId, DateTime.UtcNow);

        Assert.True(processing.IsSuccess);
        Assert.True(applied.IsSuccess);
        Assert.Equal(WebhookEventStatus.Applied, webhookEvent.Status);
        Assert.Equal(relatedPaymentId, webhookEvent.RelatedSaaSPaymentId);
    }

    [Fact]
    public void MarkApplied_can_never_be_undone_by_a_later_reject_or_fail()
    {
        var webhookEvent = CreateReceivedEvent();
        webhookEvent.MarkProcessing(DateTime.UtcNow);
        webhookEvent.MarkApplied(Guid.NewGuid(), DateTime.UtcNow);

        var rejected = webhookEvent.MarkRejected("late", DateTime.UtcNow);
        var failed = webhookEvent.MarkFailed("late", DateTime.UtcNow);

        Assert.True(rejected.IsFailure);
        Assert.True(failed.IsFailure);
        Assert.Equal(WebhookEventStatus.Applied, webhookEvent.Status);
    }

    [Fact]
    public void MarkStale_from_processing_records_the_payment_and_reason()
    {
        var webhookEvent = CreateReceivedEvent();
        var relatedPaymentId = Guid.NewGuid();
        webhookEvent.MarkProcessing(DateTime.UtcNow);

        var result = webhookEvent.MarkStale(relatedPaymentId, "SaaSPayment.InvalidState", DateTime.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.Equal(WebhookEventStatus.Stale, webhookEvent.Status);
        Assert.Equal(relatedPaymentId, webhookEvent.RelatedSaaSPaymentId);
        Assert.Equal("SaaSPayment.InvalidState", webhookEvent.ProcessingError);
    }

    private static WebhookEvent CreateReceivedEvent() =>
        WebhookEvent
            .Receive(
                PaymentProviderCode.Stripe,
                "evt_123",
                "payment_intent.succeeded",
                "{}",
                "t=1,v1=abc",
                DateTime.UtcNow
            )
            .Value;
}
