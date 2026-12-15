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

/// <summary>Una oficina bloqueada o cerrada pidió sus datos: correo y campana a quien puede liberarlos.</summary>
public sealed class OfficeExportRequestedConsumerTests
{
    private static readonly Guid Operator = Guid.Parse("11111111-1111-4111-8111-1111111111b1");
    private static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-0000000000b9");
    private static readonly DateTime RequestedAt = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private readonly RecordingEmailGateway _gateway = new();
    private readonly RecordingScribeRenderClient _scribe = new();
    private readonly NotificationDispatcherHarness _dispatcher;

    public OfficeExportRequestedConsumerTests() => _dispatcher = new(emailGateway: _gateway);

    [Fact]
    public async Task Operators_who_can_release_get_an_email_and_a_bell_that_opens_the_office()
    {
        await HandleAsync(Requested(Office));

        Assert.Equal(["ops@taxoffix.test"], _gateway.Queued.Select(r => r.To));
        var render = Assert.Single(_scribe.Renders);
        Assert.Equal(OfficeExportRequestedConsumer.EmailEventKey, render.EventKey);
        Assert.Equal("Acme Tax", render.Variables["office_name"]);
        Assert.Equal("EX-1042", render.Variables["ticket_number"]);
        Assert.Equal(true, render.Variables["is_closed"]);
        Assert.Equal(false, render.Variables["is_reminder"]);
        Assert.Equal($"http://console.test/offices/{Office}", render.Variables["console_url"]);
        var bell = Assert.Single(_dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>());
        Assert.Equal(NotificationKinds.OfficeExportRequested, bell.Kind);
        Assert.Equal(Operator, bell.RecipientUserId);
        Assert.Equal(Office.ToString(), bell.ResourceId);
    }

    [Fact]
    public async Task A_request_without_an_answer_is_announced_as_waiting()
    {
        await HandleAsync(Requested(Office) with { IsReminder = true });

        Assert.Equal(true, Assert.Single(_scribe.Renders).Variables["is_reminder"]);
        var bell = Assert.Single(_dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>());
        Assert.Equal(NotificationKinds.OfficeExportRequestWaiting, bell.Kind);
    }

    [Fact]
    public async Task The_platform_office_gets_nothing()
    {
        await HandleAsync(Requested(PlatformTenant.Id));

        Assert.Empty(_gateway.Queued);
    }

    [Theory]
    [InlineData(NotificationKinds.OfficeExportRequested)]
    [InlineData(NotificationKinds.OfficeExportRequestWaiting)]
    public void Catalog_declares_a_mandatory_alert_in_both_languages(string kind)
    {
        var entry = NotificationCatalog.GetRequired(kind);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(kind, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(kind, "es", out _));
    }

    private Task HandleAsync(OfficeExportRequestedIntegrationEvent evt) =>
        OfficeExportRequestedConsumer.Handle(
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
            NullLogger<OfficeExportRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static OfficeExportRequestedIntegrationEvent Requested(Guid office) =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000c1"),
            TenantId = PlatformTenant.Id,
            OccurredOn = RequestedAt,
            CorrelationId = "corr-export",
            RequestId = Guid.Parse("70000000-0000-0000-0000-0000000000c2"),
            OfficeTenantId = office,
            OfficeName = "Acme Tax",
            TicketNumber = "EX-1042",
            OfficeState = "Closed",
            RequestedByName = "Ana Ruiz",
            RequestedAtUtc = RequestedAt,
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
                    && code == PlatformPermissions.TenantsExportsRelease
                        ? [Operator]
                        : []
                )
            );
    }

    private sealed class OperatorEmails : IUserEmailResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<string?>(tenantId == PlatformTenant.Id && userId == Operator ? "ops@taxoffix.test" : null);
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
