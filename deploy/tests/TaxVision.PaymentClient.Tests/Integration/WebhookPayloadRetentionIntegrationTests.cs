using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Domain.Webhooks;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Scheduling;

namespace TaxVision.PaymentClient.Tests.Integration;

// F2-03 (CP-12, D-41): a los 90 días el aviso resuelto de la oficina pierde su cuerpo crudo; el fallido lo conserva.
public sealed class WebhookPayloadRetentionIntegrationTests
{
    private readonly Guid _office = Guid.NewGuid();

    [Fact]
    public async Task Resolved_webhooks_older_than_the_cutoff_lose_their_raw_payload()
    {
        var now = DateTime.UtcNow;
        var oldApplied = Event(now.AddDays(-100), applied: true);
        var oldFailed = Event(now.AddDays(-100), applied: false);
        var recentApplied = Event(now.AddDays(-10), applied: true);
        await using (var seed = NewContext(_office))
        {
            seed.WebhookEvents.AddRange(oldApplied, oldFailed, recentApplied);
            await seed.SaveChangesAsync();
        }

        try
        {
            // Sin oficina en el contexto: la limpieza es de plataforma.
            await using (var db = NewContext(Guid.Empty))
                await WebhookPayloadRetentionJob.RedactOldPayloadsAsync(
                    db,
                    now.AddDays(-90),
                    500,
                    CancellationToken.None
                );

            await using var check = NewContext(_office);
            var payloads = await check
                .WebhookEvents.IgnoreQueryFilters()
                .Where(e => e.TenantId == _office)
                .ToDictionaryAsync(e => e.Id, e => e.RawPayload);
            Assert.Equal(WebhookEvent.RedactedPayload, payloads[oldApplied.Id]);
            Assert.NotEqual(WebhookEvent.RedactedPayload, payloads[oldFailed.Id]);
            Assert.NotEqual(WebhookEvent.RedactedPayload, payloads[recentApplied.Id]);
        }
        finally
        {
            await using var clean = NewContext(_office);
            await clean.WebhookEvents.IgnoreQueryFilters().Where(e => e.TenantId == _office).ExecuteDeleteAsync();
        }
    }

    private WebhookEvent Event(DateTime receivedAt, bool applied)
    {
        var webhook = WebhookEvent
            .Receive(
                _office,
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

    private static PaymentClientDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<PaymentClientDbContext>()
                .UseSqlServer(PaymentClientIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => tenantId != Guid.Empty;

        public void SetTenant(Guid id) { }
    }
}
