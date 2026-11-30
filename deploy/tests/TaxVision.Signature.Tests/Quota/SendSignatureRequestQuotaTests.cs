using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Enviar consume una unidad de <c>signature.requests_per_period</c>, y solo una.</summary>
public sealed class SendSignatureRequestQuotaTests
{
    [Fact]
    public async Task Sending_consumes_one_unit_and_publishes_the_usage_summary()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();

        var result = await harness.SendAsync(request, Guid.NewGuid());

        Assert.True(result.IsSuccess);
        var usage = harness.CurrentUsage();
        Assert.Equal(1, usage.Used);
        Assert.Equal(0, usage.Reserved);
        var summary = Assert.Single(harness.Bus.Messages.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Equal(SignatureRequestQuota.Key, summary.Key);
        Assert.Equal("2026-11-01", summary.PeriodKey);
        Assert.Equal(1, summary.Used);
    }

    [Fact]
    public async Task Sending_again_does_not_consume_another_unit()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        await harness.SendAsync(request);

        var second = await harness.SendAsync(request);

        Assert.True(second.IsFailure);
        Assert.Equal("Signature.Request.NotEditable", second.Error.Code);
        Assert.Equal(1, harness.CurrentUsage().Used);
    }

    [Fact]
    public async Task Several_documents_and_signers_are_still_one_unit()
    {
        var harness = new SignatureQuotaHarness(limit: 10);

        var result = await harness.SendAsync(harness.Ready(documents: 3, signers: 4));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.CurrentUsage().Used);
    }

    [Fact]
    public async Task Without_quota_in_enforce_the_send_is_denied_with_its_params()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 2);
        harness.Ledger.Seed(harness.Tenant, SignatureRequestQuota.Key, "2026-11-01", used: 2);
        var request = harness.Ready();

        var result = await harness.SendAsync(request, Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal(SignatureQuotaErrors.ExceededCode, result.Error.Code);
        Assert.Equal(0L, result.Error.Params!["remaining"]);
        Assert.Equal(2L, result.Error.Params["limit"]);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), result.Error.Params["periodEndUtc"]);
        Assert.Equal(SignatureRequestStatus.Draft, request.Status);
        Assert.Empty(harness.Bus.Messages.OfType<SignatureRequestSentIntegrationEvent>());
        Assert.Equal(2, harness.CurrentUsage().Used);
    }

    [Fact]
    public async Task Unlimited_counts_and_never_denies()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: null);
        harness.Ledger.Seed(harness.Tenant, SignatureRequestQuota.Key, "2026-11-01", used: 100_000);

        var result = await harness.SendAsync(harness.Ready());

        Assert.True(result.IsSuccess);
        Assert.Equal(100_001, harness.CurrentUsage().Used);
    }

    [Fact]
    public async Task The_operation_is_the_request_id()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();

        await harness.SendAsync(request);

        Assert.Equal(
            QuotaReservationStatus.Committed,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
    }
}
