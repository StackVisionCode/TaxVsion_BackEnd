using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// Un envío automático desde un formulario sin cuota (Enforce) avisa a la oficina con un evento aditivo, una sola
/// vez por solicitud: el <c>EventId</c> sale de la solicitud. El envío manual responde el error y no avisa.
/// </summary>
public sealed class AutoSendBlockedByQuotaNoticeTests
{
    [Fact]
    public async Task The_blocked_automatic_send_publishes_the_notice_with_the_request_name_and_period()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 0);
        var request = harness.Ready();

        await harness.SendAsync(request, sentBy: null);

        var notice = Assert.Single(harness.Bus.Messages.OfType<SignatureAutoSendBlockedByQuotaIntegrationEvent>());
        Assert.Equal(harness.Tenant, notice.TenantId);
        Assert.Equal(request.Id, notice.SignatureRequestId);
        Assert.Equal(request.Title, notice.Title);
        Assert.Equal(0, notice.Limit);
        Assert.NotNull(notice.PeriodEndUtc);
    }

    [Fact]
    public async Task A_retry_of_the_same_request_publishes_the_same_event_id()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 0);
        var request = harness.Ready();

        await harness.SendAsync(request, sentBy: null);
        await harness.SendAsync(request, sentBy: null);

        var notices = harness.Bus.Messages.OfType<SignatureAutoSendBlockedByQuotaIntegrationEvent>().ToArray();
        Assert.Equal(2, notices.Length);
        Assert.Equal(notices[0].EventId, notices[1].EventId);
        Assert.NotEqual(Guid.Empty, notices[0].EventId);
    }

    [Fact]
    public async Task A_manual_send_without_quota_does_not_publish_the_notice()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 0);

        var result = await harness.SendAsync(harness.Ready(), sentBy: harness.Author);

        Assert.True(result.IsFailure);
        Assert.Empty(harness.Bus.Messages.OfType<SignatureAutoSendBlockedByQuotaIntegrationEvent>());
    }

    [Fact]
    public async Task In_measure_mode_the_automatic_send_goes_out_without_notice()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Measure, limit: 0);

        var result = await harness.SendAsync(harness.Ready(), sentBy: null);

        Assert.True(result.IsSuccess);
        Assert.Empty(harness.Bus.Messages.OfType<SignatureAutoSendBlockedByQuotaIntegrationEvent>());
    }
}
