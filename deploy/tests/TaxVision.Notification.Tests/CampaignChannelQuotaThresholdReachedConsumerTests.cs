using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// PB2: la cuota gratuita de Push o In-App de la oficina llegó al 80 % (campana) o al 100 % (campana y correo). Va al
/// dueño y a quien tiene <c>campaigns.manage</c>, cada uno en su idioma, una sola vez por evento y destinatario.
/// </summary>
public sealed class CampaignChannelQuotaThresholdReachedConsumerTests
{
    private static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-000000000003");
    private static readonly Guid Owner = Guid.Parse("11111111-1111-4111-8111-111111111113");
    private static readonly Guid Manager = Guid.Parse("11111111-1111-4111-8111-111111111114");
    private static readonly Guid EventId = Guid.Parse("70000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task At_100_percent_the_owner_and_managers_get_bell_and_email_in_their_language()
    {
        var h = new Harness();
        h.Locales.ByUser[Manager] = "es";

        await h.HandleAsync(Reached(100));

        Assert.Equal(["manager@office.test", "owner@office.test"], h.Gateway.Queued.Select(email => email.To).Order());
        Assert.All(
            h.Gateway.Queued,
            email => Assert.Equal(NotificationKinds.CampaignsChannelQuotaReached, email.NotificationKind)
        );
        // El gateway deduplica por evento, plantilla y destinatario: una reentrega no manda otro correo.
        Assert.All(h.Gateway.Queued, email => Assert.Equal(EventId, email.RelatedEventId));
        Assert.All(
            h.Scribe.Renders,
            render => Assert.Equal(CampaignChannelQuotaThresholdReachedConsumer.EmailEventKey, render.EventKey)
        );
        Assert.Equal(
            ["En", "Es"],
            h.Scribe.Renders.Select(render => (string)render.Variables["language"]!).Distinct().Order()
        );
        var variables = h.Scribe.Renders[0].Variables;
        Assert.Equal("push", variables["channel_label"]);
        Assert.Equal("100,000", variables["limit_label"]);
        Assert.Equal("https://acme.taxoffix.io/campaigns", variables["campaigns_url"]);
        Assert.Equal([Owner, Manager], h.InAppRows.Select(row => row.RecipientUserId).Distinct().Order());
        Assert.All(h.InAppRows, row => Assert.Equal(NotificationKinds.CampaignsChannelQuotaReached, row.Kind));
    }

    [Fact]
    public async Task At_80_percent_only_the_bell_rings()
    {
        var h = new Harness();

        await h.HandleAsync(Reached(80));

        Assert.Empty(h.Gateway.Queued);
        Assert.Empty(h.Scribe.Renders);
        Assert.All(h.InAppRows, row => Assert.Equal(NotificationKinds.CampaignsChannelQuotaApproaching, row.Kind));
        Assert.All(h.InAppRows, row => Assert.Equal("push", row.Params["channel"]));
        Assert.Equal([Owner, Manager], h.InAppRows.Select(row => row.RecipientUserId).Order());
    }

    [Fact]
    public void The_catalog_sends_the_used_up_notice_by_bell_and_email_and_the_warning_by_bell()
    {
        var reached = NotificationCatalog.GetRequired(NotificationKinds.CampaignsChannelQuotaReached);
        var approaching = NotificationCatalog.GetRequired(NotificationKinds.CampaignsChannelQuotaApproaching);

        Assert.Contains(NotificationChannel.Email, reached.AllowedChannels);
        Assert.Contains(NotificationChannel.InApp, reached.AllowedChannels);
        Assert.DoesNotContain(NotificationChannel.Email, approaching.AllowedChannels);
    }

    private static CampaignChannelQuotaThresholdReachedIntegrationEvent Reached(int threshold) =>
        new()
        {
            EventId = EventId,
            TenantId = Office,
            Channel = "Push",
            Key = "campaigns.push_recipients_per_period",
            ThresholdPercent = threshold,
            Limit = 100_000,
            Consumed = 100_000,
            PeriodKey = "2026-11-01",
            PeriodEndUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        };

    private sealed class Harness
    {
        public RecordingEmailGateway Gateway { get; } = new();
        private NotificationDispatcherHarness? dispatcher;

        public NotificationDispatcherHarness Dispatcher => dispatcher ??= new(emailGateway: Gateway);
        public RecordingScribeRenderClient Scribe { get; } = new();
        public FixedRecipientLocale Locales { get; } = FixedRecipientLocale.English;

        public IReadOnlyList<InAppNotificationRequestedIntegrationEvent> InAppRows =>
            Dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>().ToArray();

        public Task HandleAsync(CampaignChannelQuotaThresholdReachedIntegrationEvent evt) =>
            CampaignChannelQuotaThresholdReachedConsumer.Handle(
                evt,
                Dispatcher.Dispatcher,
                new OfficeResolver(),
                new OfficeEmails(),
                Scribe,
                new FakeTenantHostResolver("acme.taxoffix.io"),
                Options.Create(new PortalOptions()),
                Locales,
                new PassThroughCorrelation(),
                default
            );
    }

    private sealed class OfficeResolver : IRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
            NotificationAudience audience,
            RecipientValidation validation,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                Result.Success<IReadOnlyList<Guid>>(
                    audience switch
                    {
                        TenantOwnerAudience => [Owner],
                        ByPermission { PermissionCode: CampaignsPermissions.Manage } => [Owner, Manager],
                        _ => [],
                    }
                )
            );
    }

    private sealed class OfficeEmails : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(
                userId == Owner ? "owner@office.test"
                : userId == Manager ? "manager@office.test"
                : null
            );
    }

    private sealed class PassThroughCorrelation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = string.Empty;

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
