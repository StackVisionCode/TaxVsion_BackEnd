using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers.Communication;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

public sealed class InAppRejectedConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid SourceEventId = Guid.NewGuid();

    [Fact]
    public async Task Marks_the_log_failed()
    {
        var (logs, log) = SentInAppLog();

        await Handle(logs, Rejected());

        Assert.Equal(NotificationStatus.Failed, log.Status);
        Assert.Equal("rejected_by_communication: InvalidPayload (params.title)", log.Error);
        Assert.Equal(1, logs.Saves);
    }

    [Fact]
    public async Task Rejection_without_kind_does_not_touch_any_log()
    {
        var (logs, log) = SentInAppLog();

        await Handle(logs, Rejected() with { Kind = string.Empty });

        Assert.Equal(NotificationStatus.Sent, log.Status);
        Assert.Equal(0, logs.Saves);
    }

    [Fact]
    public async Task Rejection_from_another_tenant_does_not_touch_the_log()
    {
        var (logs, log) = SentInAppLog();

        await Handle(logs, Rejected() with { TenantId = Guid.NewGuid() });

        Assert.Equal(NotificationStatus.Sent, log.Status);
    }

    [Fact]
    public async Task A_rejected_campaign_notice_reports_its_unit_failed_once()
    {
        var logs = new MemoryLogStatusRepository();
        var sends = new CampaignSends();
        var campaignId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var send = CampaignDispatchSend.ReserveInApp(TenantId, "d-1", campaignId, runId, DateTime.UtcNow);
        send.MarkAccepted(SourceEventId.ToString(), DateTime.UtcNow);
        sends.Rows.Add(send);
        var rejected = Rejected() with { Kind = NotificationKinds.CampaignPromotion };

        var first = await Handle(logs, rejected, sends);
        var again = await Handle(logs, rejected, sends);

        Assert.NotNull(first);
        Assert.Equal((campaignId, runId, "d-1"), (first.CampaignId, first.RunId, first.DispatchId));
        Assert.Equal(("Failed", "content_rejected"), (first.Outcome, first.Reason));
        Assert.Equal(CampaignDispatchSendStatus.Failed, send.Status);
        Assert.Null(again);
    }

    [Fact]
    public async Task A_rejection_that_is_not_a_campaign_reports_nothing_to_campaigns()
    {
        var (logs, _) = SentInAppLog();

        Assert.Null(await Handle(logs, Rejected(), new CampaignSends()));
    }

    private static Task<CampaignDispatchResultIntegrationEvent?> Handle(
        MemoryLogStatusRepository logs,
        InAppNotificationRejectedIntegrationEvent evt,
        CampaignSends? sends = null
    ) =>
        InAppRejectedConsumer.Handle(
            evt,
            logs,
            sends ?? new CampaignSends(),
            logs,
            new RecordingDispatchMetrics(),
            new FixedCorrelationContext(),
            NullLogger<InAppNotificationRejectedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private sealed class CampaignSends : ICampaignDispatchSendRepository
    {
        public List<CampaignDispatchSend> Rows { get; } = [];

        public Task<CampaignDispatchSend?> FindAsync(
            Guid tenantId,
            string dispatchId,
            CancellationToken ct = default
        ) => Task.FromResult(Rows.FirstOrDefault(x => x.TenantId == tenantId && x.DispatchId == dispatchId));

        public Task<CampaignDispatchSend?> FindInAppNoticeAsync(
            Guid tenantId,
            Guid sourceEventId,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                Rows.LastOrDefault(x => x.TenantId == tenantId && x.ProviderMessageId == sourceEventId.ToString())
            );

        public Task AddAsync(CampaignDispatchSend send, CancellationToken ct = default)
        {
            Rows.Add(send);
            return Task.CompletedTask;
        }
    }

    private static InAppNotificationRejectedIntegrationEvent Rejected() =>
        new()
        {
            TenantId = TenantId,
            SourceEventId = SourceEventId,
            RecipientUserId = UserId,
            Kind = NotificationKinds.TasksTaskOverdue,
            Reason = "InvalidPayload",
            Detail = "params.title",
        };

    private static (MemoryLogStatusRepository Logs, NotificationLog Log) SentInAppLog()
    {
        var log = NotificationLog
            .Create(
                TenantId,
                NotificationChannel.InApp,
                NotificationRecipient.ForUser(UserId),
                "Task overdue",
                "task.overdue",
                SourceEventId,
                correlationId: null,
                kind: NotificationKinds.TasksTaskOverdue
            )
            .Value;
        log.MarkSent();
        var logs = new MemoryLogStatusRepository();
        logs.Logs.Add(log);
        return (logs, log);
    }
}
