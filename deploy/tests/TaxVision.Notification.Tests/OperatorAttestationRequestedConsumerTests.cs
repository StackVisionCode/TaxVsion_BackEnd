using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Solicitud de firma del aviso de confidencialidad (DV2-22): un correo al operador con el enlace a la consola, sin el
/// texto del aviso, y uno solo aunque el evento llegue dos veces.
/// </summary>
public sealed class OperatorAttestationRequestedConsumerTests
{
    private const string OperatorEmail = "nora@platform.test";

    [Fact]
    public async Task Same_event_twice_sends_one_email()
    {
        var context = new Context();
        var evt = Event();

        await context.HandleAsync(evt);
        await context.HandleAsync(evt);

        Assert.Equal(1, context.Sent);
        var email = context.Requests[0];
        Assert.Equal(OperatorEmail, email.To);
        Assert.Equal(evt.UserId, email.RecipientUserId);
        Assert.Equal(evt.EventId, email.RelatedEventId);
    }

    [Fact]
    public async Task Email_links_the_console_and_carries_only_the_version()
    {
        var context = new Context();

        await context.HandleAsync(Event());

        var (eventKey, variables) = Assert.Single(context.Scribe.Calls);
        Assert.Equal(OperatorAttestationRequestedConsumer.EmailEventKey, eventKey);
        Assert.Equal(3, variables["notice_version"]);
        Assert.Equal("https://console.taxoffix.test", variables["console_url"]);
    }

    [Fact]
    public async Task Without_a_fixed_url_the_console_comes_from_the_platform_domain()
    {
        var context = new Context(fixedConsoleUrl: "");

        await context.HandleAsync(Event());

        Assert.Equal("https://admin.taxoffix.io", Assert.Single(context.Scribe.Calls).Variables["console_url"]);
    }

    [Fact]
    public async Task Operator_without_email_gets_nothing()
    {
        var context = new Context(email: null);

        await context.HandleAsync(Event());

        Assert.Equal(0, context.Sent);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_security_email()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.AuthOperatorAttestationRequested);

        Assert.Equal(NotificationCatalogCategory.Security, entry.Category);
        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
    }

    private static OperatorAttestationRequestedIntegrationEvent Event() =>
        new()
        {
            TenantId = PlatformTenant.Id,
            CorrelationId = "corr-attestation",
            UserId = Guid.NewGuid(),
            NoticeVersionId = Guid.NewGuid(),
            NoticeVersion = 3,
        };

    private sealed class Context(
        string? email = OperatorEmail,
        string fixedConsoleUrl = "https://console.taxoffix.test/"
    )
    {
        private readonly CapturingIntegrationEventPublisher _gatewayPublisher = new();

        public List<EmailDispatchRequest> Requests { get; } = [];
        public RecordingScribe Scribe { get; } = new();

        public int Sent =>
            _gatewayPublisher.Published.OfType<NotificationsEmailSendRequestedIntegrationEvent>().Count()
            + _gatewayPublisher.SentToQueue.Count(sent =>
                sent.Message is NotificationsEmailSendRequestedIntegrationEvent
            );

        public Task HandleAsync(OperatorAttestationRequestedIntegrationEvent evt) =>
            OperatorAttestationRequestedConsumer.Handle(
                evt,
                Dispatcher.Dispatcher,
                new FixedUserEmails(email),
                Scribe,
                Options.Create(new PortalOptions { PlatformConsoleBaseUrl = fixedConsoleUrl }),
                TestPlatform.Settings,
                FixedRecipientLocale.English,
                new TestCorrelationContext(),
                NullLogger<OperatorAttestationRequestedIntegrationEvent>.Instance,
                CancellationToken.None
            );

        private NotificationDispatcherHarness? _dispatcher;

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
