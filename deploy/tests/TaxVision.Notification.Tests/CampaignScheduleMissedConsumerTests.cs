using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Campaña que venció con la oficina sin campañas: solo campana, a quien administra o envía campañas.</summary>
public sealed class CampaignScheduleMissedConsumerTests
{
    private static readonly Guid Manager = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Sender = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid Campaign = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");

    [Fact]
    public async Task Pide_confirmar_la_campaña_a_quien_administra_o_envia()
    {
        var harness = Harness();

        await HandleAsync(harness, Event("Spring promo"));

        Assert.Equal(new[] { Manager, Sender }, harness.InAppRecipients.Order());
        var row = harness.InAppRows[0];
        Assert.Equal(NotificationKinds.CampaignsScheduleMissed, row.Kind);
        Assert.Equal("campaign", row.ResourceType);
        Assert.Equal(Campaign.ToString(), row.ResourceId);
        Assert.Equal("Spring promo", row.Params["campaign"]);
        Assert.StartsWith("2026-12-01T15:00:00", row.Params["dueAt"]);
        Assert.Empty(harness.Postmaster);
        Assert.Empty(harness.Pushes);
    }

    [Fact]
    public async Task Una_campaña_sin_nombre_no_deja_el_texto_vacio()
    {
        var harness = Harness();

        await HandleAsync(harness, Event(" "));

        Assert.Equal("Untitled campaign", harness.InAppRows[0].Params["campaign"]);
    }

    private static CampaignScheduleMissedIntegrationEvent Event(string name) =>
        new()
        {
            TenantId = OffboardingNoticeHarness.TenantId,
            CorrelationId = "c",
            ScheduleId = Guid.NewGuid(),
            CampaignId = Campaign,
            CampaignName = name,
            DueAtUtc = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc),
        };

    private static OffboardingNoticeHarness Harness() =>
        new(
            active: [Manager, Sender],
            byPermission: new Dictionary<string, IReadOnlyList<Guid>>
            {
                ["campaigns.manage"] = [Manager],
                ["campaigns.send"] = [Sender, Manager],
            }
        );

    private static Task HandleAsync(OffboardingNoticeHarness harness, CampaignScheduleMissedIntegrationEvent evt) =>
        CampaignScheduleMissedConsumer.Handle(
            evt,
            harness.Dispatcher,
            harness.Resolver,
            harness.Correlation,
            CancellationToken.None
        );
}
