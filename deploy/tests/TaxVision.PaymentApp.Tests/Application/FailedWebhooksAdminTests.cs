using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Webhooks fallidos, rechazados, viejos o en revisión (NEW-PAY-11): sin payload crudo ni firma.</summary>
public sealed class FailedWebhooksAdminTests
{
    [Fact]
    public void Response_has_no_raw_payload_or_signature()
    {
        var names = typeof(WebhookEventAdminResponse).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(names, n => n.Contains("Payload") || n.Contains("Signature"));
        Assert.Empty(
            PaymentPii.ForbiddenProperties(typeof(WebhookEventAdminResponse), "RawPayload", "SignatureHeader")
        );
    }

    [Fact]
    public async Task Caps_page_size_and_keeps_only_problem_statuses()
    {
        var reader = new FakeSaaSPaymentAdminReader();

        var result = await ListFailedWebhooksAdminHandler.Handle(
            new ListFailedWebhooksAdminQuery(
                [WebhookEventStatus.Failed, WebhookEventStatus.Applied],
                PaymentProviderCode.Stripe,
                null,
                null,
                Page: 1,
                PageSize: 1000
            ),
            reader,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(ListFailedWebhooksAdminHandler.MaxPageSize, reader.LastWebhookPageSize);
        Assert.Equal([WebhookEventStatus.Failed], reader.LastWebhookFilter!.Statuses);
    }

    [Fact]
    public async Task Without_statuses_lists_every_problem_status()
    {
        var reader = new FakeSaaSPaymentAdminReader
        {
            Webhooks =
            [
                new WebhookEventRow(
                    Guid.NewGuid(),
                    PaymentProviderCode.Stripe,
                    "evt_1",
                    "payment_intent.payment_failed",
                    WebhookEventStatus.Failed,
                    "Payload could not be parsed.",
                    DateTime.UtcNow,
                    null,
                    null,
                    null
                ),
            ],
        };

        var result = await ListFailedWebhooksAdminHandler.Handle(
            new ListFailedWebhooksAdminQuery(null, null, null, null, 1, 50),
            reader,
            CancellationToken.None
        );

        Assert.Equal(
            [
                WebhookEventStatus.Rejected,
                WebhookEventStatus.Failed,
                WebhookEventStatus.Stale,
                WebhookEventStatus.NeedsReview,
            ],
            reader.LastWebhookFilter!.Statuses
        );
        var item = Assert.Single(result.Value.Items);
        Assert.Equal("Failed", item.Status);
        Assert.Equal(1, result.Value.TotalCount);
    }
}
