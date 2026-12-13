using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.PlatformOps;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests.PlatformOps;

/// <summary>SP-37: una alerta de seguridad de Auth avisa a los operadores por correo y campana; abre las alertas.</summary>
public sealed class PlatformSecurityAlertConsumerTests
{
    private static readonly Guid Operator = Guid.Parse("11111111-1111-4111-8111-1111111111c1");
    private static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-0000000000c9");
    private static readonly Guid AlertId = Guid.Parse("70000000-0000-0000-0000-0000000000c2");
    private static readonly DateTime DetectedAt = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private readonly RecordingEmailGateway _gateway = new();
    private readonly RecordingScribeRenderClient _scribe = new();
    private readonly NotificationDispatcherHarness _dispatcher;

    public PlatformSecurityAlertConsumerTests() => _dispatcher = new(emailGateway: _gateway);

    [Fact]
    public async Task Operators_get_an_email_and_a_bell_that_opens_the_alerts()
    {
        await HandleAsync(Alert("failed_logins_by_ip"));

        Assert.Equal(["sec@taxoffix.test"], _gateway.Queued.Select(r => r.To));
        var render = Assert.Single(_scribe.Renders);
        Assert.Equal(PlatformSecurityAlertConsumer.EmailEventKey, render.EventKey);
        Assert.Equal("failed_logins_by_ip", render.Variables["kind"]);
        Assert.Equal(31, render.Variables["count"]);
        Assert.Equal(15, render.Variables["window_minutes"]);
        Assert.Equal("203.0.113.x", render.Variables["ip_address"]);
        Assert.Equal(Office.ToString(), render.Variables["office_id"]);
        Assert.Equal("http://console.test/security/alerts", render.Variables["console_url"]);
        var bell = Assert.Single(_dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>());
        Assert.Equal(NotificationKinds.PlatformSecurityAlert, bell.Kind);
        Assert.Equal(Operator, bell.RecipientUserId);
        Assert.Equal(AlertId.ToString(), bell.ResourceId);
    }

    [Fact]
    public async Task An_unknown_kind_sends_nothing()
    {
        await HandleAsync(Alert(""));

        Assert.Empty(_gateway.Queued);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_alert_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.PlatformSecurityAlert);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.PlatformSecurityAlert, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.PlatformSecurityAlert, "es", out _));
    }

    private Task HandleAsync(PlatformSecurityAlertRaisedIntegrationEvent evt) =>
        PlatformSecurityAlertConsumer.Handle(
            evt,
            _dispatcher.Dispatcher,
            new OperatorResolver(),
            new OperatorEmails(),
            _scribe,
            FixedRecipientLocale.English,
            Microsoft.Extensions.Options.Options.Create(
                new PortalOptions { PlatformConsoleBaseUrl = "http://console.test/" }
            ),
            TestPlatform.Settings,
            new PassThroughCorrelation(),
            NullLogger<PlatformSecurityAlertRaisedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static PlatformSecurityAlertRaisedIntegrationEvent Alert(string kind) =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000c1"),
            TenantId = PlatformTenant.Id,
            OccurredOn = DetectedAt,
            CorrelationId = "corr-security",
            AlertId = AlertId,
            Kind = kind,
            SubjectTenantId = Office,
            MaskedIp = "203.0.113.x",
            Count = 31,
            WindowMinutes = 15,
            DetectedAtUtc = DetectedAt,
        };

    private sealed class OperatorResolver : IRecipientResolver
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
                    audience is ByPermission { TenantId: var tenant, PermissionCode: var code }
                    && tenant == PlatformTenant.Id
                    && code == PlatformPermissions.SecurityEventsRead
                        ? [Operator]
                        : []
                )
            );
    }

    private sealed class OperatorEmails : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(tenantId == PlatformTenant.Id && userId == Operator ? "sec@taxoffix.test" : null);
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
