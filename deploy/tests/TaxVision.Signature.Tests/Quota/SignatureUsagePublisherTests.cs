using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Signature.Application.Quota;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// Resumen de uso regulado: uno cada 5 minutos por oficina; lo que no sale queda en una puesta al día programada; el
/// cruce del 80 % y del 100 % sale enseguida.
/// </summary>
public sealed class SignatureUsagePublisherTests
{
    [Fact]
    public async Task A_second_send_within_five_minutes_schedules_one_catch_up()
    {
        var harness = new SignatureQuotaHarness(limit: 100);
        await harness.SendAsync(harness.Ready());
        await harness.SendAsync(harness.Ready());
        await harness.SendAsync(harness.Ready());

        Assert.Single(harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        var catchUp = Assert.Single(harness.Bus.Messages.OfType<PublishSignatureUsageSummaryCommand>());
        Assert.Equal(harness.Tenant, catchUp.TenantId);
        Assert.Equal("2026-11-01", catchUp.PeriodKey);
    }

    [Fact]
    public async Task After_five_minutes_the_summary_goes_out_again()
    {
        var harness = new SignatureQuotaHarness(limit: 100);
        await harness.SendAsync(harness.Ready());
        harness.Clock.NowUtc = harness.Clock.NowUtc.AddMinutes(6);

        await harness.SendAsync(harness.Ready());

        Assert.Equal(2, harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>().Count());
    }

    [Fact]
    public async Task Crossing_eighty_percent_publishes_immediately()
    {
        var harness = new SignatureQuotaHarness(limit: 5);
        harness.Ledger.Seed(harness.Tenant, SignatureRequestQuota.Key, "2026-11-01", used: 2);
        await harness.SendAsync(harness.Ready());

        await harness.SendAsync(harness.Ready());

        var summaries = harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>().ToList();
        Assert.Equal(2, summaries.Count);
        Assert.Equal(4, summaries[^1].Used);
    }

    [Fact]
    public async Task The_catch_up_publishes_the_counter_as_it_is()
    {
        var harness = new SignatureQuotaHarness(limit: 100);
        await harness.SendAsync(harness.Ready());
        await harness.SendAsync(harness.Ready());
        var catchUp = harness.Bus.Messages.OfType<PublishSignatureUsageSummaryCommand>().Single();
        harness.Bus.Messages.Clear();

        await PublishSignatureUsageSummaryHandler.Handle(catchUp, harness.Quota(), harness.Bus, CancellationToken.None);

        var summary = Assert.Single(harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Equal(2, summary.Used);
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), summary.PeriodStartUtc);
    }

    [Fact]
    public async Task The_daily_republish_sends_the_current_period()
    {
        var harness = new SignatureQuotaHarness(limit: 100);
        await harness.SendAsync(harness.Ready());
        harness.Bus.Messages.Clear();

        await PublishSignatureUsageSummaryHandler.Handle(
            new PublishSignatureUsageSummaryCommand(harness.Tenant),
            harness.Quota(),
            harness.Bus,
            CancellationToken.None
        );

        var summary = Assert.Single(harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Equal("2026-11-01", summary.PeriodKey);
        Assert.Equal(1, summary.Used);
    }
}
