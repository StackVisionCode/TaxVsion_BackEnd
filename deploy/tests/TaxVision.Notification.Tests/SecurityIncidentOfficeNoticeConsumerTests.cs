using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// V2-F3-L07 (DV2-22): aviso de un incidente de seguridad a los administradores de la oficina afectada (dueño y quien
/// tiene settings.manage). Solo lleva los datos de esa oficina y sale una vez por destinatario aunque el evento se
/// repita.
/// </summary>
public sealed class SecurityIncidentOfficeNoticeConsumerTests
{
    private static readonly Guid EventId = Guid.Parse("70000000-0000-0000-0000-000000000071");
    private static readonly Guid IncidentId = Guid.Parse("40000000-0000-0000-0000-000000000071");

    [Fact]
    public async Task Same_event_twice_sends_once()
    {
        var context = new Context();

        await context.HandleAsync(Notice());
        await context.HandleAsync(Notice());

        Assert.Equal(2, context.Sent);
        Assert.Equal(["admin@office.test", "owner@office.test"], context.Requests.Select(r => r.To).Distinct().Order());
        Assert.All(context.Requests, request => Assert.Equal(EventId, request.RelatedEventId));
    }

    [Fact]
    public async Task Email_carries_only_this_office_data()
    {
        var context = new Context();

        await context.HandleAsync(Notice());

        var (eventKey, variables) = context.Scribe.Calls[0];
        Assert.Equal(SecurityIncidentOfficeNoticeConsumer.EmailEventKey, eventKey);
        Assert.Equal(420, variables["affected_count"]);
        Assert.Equal("High", variables["severity"]);
        Assert.Equal("NotEncrypted", variables["data_encryption"]);
        Assert.NotNull(variables["discovered_at"]);
        Assert.DoesNotContain(variables.Keys, key => key.Contains("tenant", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Platform_or_empty_tenant_gets_nothing()
    {
        var context = new Context();

        await context.HandleAsync(Notice() with { TenantId = PlatformTenant.Id });
        await context.HandleAsync(Notice() with { TenantId = Guid.Empty });

        Assert.Equal(0, context.Sent);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_security_notice_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.AuthSecurityIncidentOfficeNotice);

        Assert.Equal(NotificationCatalogCategory.Security, entry.Category);
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.AuthSecurityIncidentOfficeNotice, "es", out _));
    }

    private static SecurityIncidentOfficeNoticeRequestedIntegrationEvent Notice() =>
        new()
        {
            EventId = EventId,
            TenantId = OfficeAdminAlertTestKit.Office,
            CorrelationId = "corr-incident",
            IncidentId = IncidentId,
            DiscoveredAtUtc = new DateTime(2026, 11, 30, 14, 0, 0, DateTimeKind.Utc),
            Severity = "High",
            AffectedCount = 420,
            DataEncryption = "NotEncrypted",
        };

    private sealed class Context
    {
        private readonly CapturingIntegrationEventPublisher _gatewayPublisher = new();
        private readonly OfficeAdminAlertTestKit _kit = new(SecurityIncidentOfficeNoticeConsumer.AdminPermission);
        private NotificationDispatcherHarness? _dispatcher;

        public List<EmailDispatchRequest> Requests { get; } = [];
        public RecordingScribe Scribe { get; } = new();

        public int Sent =>
            _gatewayPublisher.Published.OfType<NotificationsEmailSendRequestedIntegrationEvent>().Count()
            + _gatewayPublisher.SentToQueue.Count(sent =>
                sent.Message is NotificationsEmailSendRequestedIntegrationEvent
            );

        public Task HandleAsync(SecurityIncidentOfficeNoticeRequestedIntegrationEvent evt) =>
            SecurityIncidentOfficeNoticeConsumer.Handle(
                evt,
                Dispatcher.Dispatcher,
                _kit.Resolver,
                _kit.Emails,
                Scribe,
                _kit.Locales,
                _kit.Correlation,
                NullLogger<SecurityIncidentOfficeNoticeRequestedIntegrationEvent>.Instance,
                CancellationToken.None
            );

        private NotificationDispatcherHarness Dispatcher =>
            _dispatcher ??= new(
                emailGateway: new RecordingGateway(
                    new EventBasedEmailDispatchGateway(
                        _gatewayPublisher,
                        new MemoryLogs(),
                        new NoOpUnitOfWork(),
                        TestDeliveryGates.Open(),
                        NullLogger<EventBasedEmailDispatchGateway>.Instance
                    ),
                    Requests
                )
            );
    }

    private sealed class RecordingGateway(IEmailDispatchGateway inner, List<EmailDispatchRequest> queued)
        : IEmailDispatchGateway
    {
        public Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
        {
            queued.Add(request);
            return inner.QueueEmailAsync(request, ct);
        }
    }

    // Deduplica por evento, plantilla y destinatario, como el repositorio de SQL.
    private sealed class MemoryLogs : INotificationLogRepository
    {
        private readonly List<NotificationLog> _logs = [];

        public Task AddAsync(NotificationLog log, CancellationToken ct = default)
        {
            _logs.Add(log);
            return Task.CompletedTask;
        }

        public Task<NotificationLog?> GetByRelatedEventIdAsync(
            Guid tenantId,
            Guid relatedEventId,
            string templateKey,
            string recipient,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                _logs.FirstOrDefault(log =>
                    log.TenantId == tenantId
                    && log.RelatedEventId == relatedEventId
                    && log.TemplateKey == templateKey
                    && log.Recipient == recipient
                )
            );

        public Task<NotificationLog?> GetByRelatedEventAsync(
            Guid tenantId,
            Guid relatedEventId,
            string kind,
            NotificationChannel channel,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult<NotificationLog?>(null);

        public Task<(IReadOnlyList<NotificationLog> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            NotificationStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult<(IReadOnlyList<NotificationLog>, int)>((_logs, _logs.Count));
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class RecordingScribe : IScribeRenderClient
    {
        public List<(string EventKey, IReadOnlyDictionary<string, object?> Variables)> Calls { get; } = [];

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ScribeRenderAudience.Staff, ct);

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        )
        {
            Calls.Add((eventKey, variables));
            return Task.FromResult(Result.Success(new ScribeRenderedEmail("Subject", "<p>html</p>", "text")));
        }

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => ScribeTestDefaults.TextUnsupported();
    }
}
