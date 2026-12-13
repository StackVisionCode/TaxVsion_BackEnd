using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;
using TaxVision.PaymentApp.Infrastructure.Scheduling;

namespace TaxVision.PaymentApp.Tests.Integration;

// F2-03 (CP-12, D-41): a los 90 días el aviso resuelto pierde su cuerpo crudo; el fallido lo conserva.
public sealed class WebhookPayloadRetentionIntegrationTests
{
    [Fact]
    public async Task Resolved_webhooks_older_than_the_cutoff_lose_their_raw_payload()
    {
        var now = DateTime.UtcNow;
        var oldApplied = Event(now.AddDays(-100), applied: true);
        var oldFailed = Event(now.AddDays(-100), applied: false);
        var recentApplied = Event(now.AddDays(-10), applied: true);
        await using (var seed = PaymentAppTenantPurgeDatabase.NewContext())
        {
            seed.WebhookEvents.AddRange(oldApplied, oldFailed, recentApplied);
            await seed.SaveChangesAsync();
        }

        try
        {
            await using (var db = PaymentAppTenantPurgeDatabase.NewContext())
                await WebhookPayloadRetentionJob.RedactOldPayloadsAsync(
                    db,
                    now.AddDays(-90),
                    500,
                    CancellationToken.None
                );

            await using var check = PaymentAppTenantPurgeDatabase.NewContext();
            var payloads = await check
                .WebhookEvents.Where(e => e.Id == oldApplied.Id || e.Id == oldFailed.Id || e.Id == recentApplied.Id)
                .ToDictionaryAsync(e => e.Id, e => e.RawPayload);
            Assert.Equal(WebhookEvent.RedactedPayload, payloads[oldApplied.Id]);
            Assert.NotEqual(WebhookEvent.RedactedPayload, payloads[oldFailed.Id]);
            Assert.NotEqual(WebhookEvent.RedactedPayload, payloads[recentApplied.Id]);
        }
        finally
        {
            await using var clean = PaymentAppTenantPurgeDatabase.NewContext();
            await clean
                .WebhookEvents.Where(e => e.Id == oldApplied.Id || e.Id == oldFailed.Id || e.Id == recentApplied.Id)
                .ExecuteDeleteAsync();
        }
    }

    private static WebhookEvent Event(DateTime receivedAt, bool applied)
    {
        var webhook = WebhookEvent
            .Receive(
                PaymentProviderCode.Stripe,
                $"evt_{Guid.NewGuid():N}",
                "payment_intent.succeeded",
                "{\"billing_details\":{\"name\":\"Ana\"}}",
                "t=1,v1=abc",
                receivedAt
            )
            .Value;
        webhook.MarkProcessing(receivedAt);
        if (applied)
            webhook.MarkApplied(null, receivedAt);
        else
            webhook.MarkFailed("boom", receivedAt);
        return webhook;
    }
}
