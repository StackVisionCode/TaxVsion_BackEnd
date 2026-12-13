using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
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

/// <summary>CP-11: una purga estancada avisa a los operadores por correo y campana; la campana abre la oficina.</summary>
public sealed class TenantPurgeStalledConsumerTests
{
    private static readonly Guid Operator = Guid.Parse("11111111-1111-4111-8111-1111111111b1");
    private static readonly Guid Office = Guid.Parse("20000000-0000-0000-0000-0000000000b9");
    private static readonly DateTime StalledAt = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private readonly RecordingEmailGateway _gateway = new();
    private readonly RecordingScribeRenderClient _scribe = new();
    private readonly NotificationDispatcherHarness _dispatcher;

    public TenantPurgeStalledConsumerTests() => _dispatcher = new(emailGateway: _gateway);

    [Fact]
    public async Task Operators_get_an_email_and_a_bell_that_opens_the_office()
    {
        await HandleAsync(Stalled(Office));

        Assert.Equal(["ops@taxoffix.test"], _gateway.Queued.Select(r => r.To));
        var render = Assert.Single(_scribe.Renders);
        Assert.Equal(TenantPurgeStalledConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(Office.ToString(), render.Variables["office_id"]);
        Assert.Equal("Customer, Documents", render.Variables["pending_services"]);
        Assert.Equal(3, render.Variables["attempts"]);
        Assert.Equal($"http://console.test/offices/{Office}", render.Variables["console_url"]);
        var bell = Assert.Single(_dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>());
        Assert.Equal(NotificationKinds.TenantPurgeStalled, bell.Kind);
        Assert.Equal(Operator, bell.RecipientUserId);
        Assert.Equal(Office.ToString(), bell.ResourceId);
    }

    [Fact]
    public async Task The_platform_office_gets_nothing()
    {
        await HandleAsync(Stalled(PlatformTenant.Id));

        Assert.Empty(_gateway.Queued);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_alert_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.TenantPurgeStalled);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeStalled, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.TenantPurgeStalled, "es", out _));
    }

    private Task HandleAsync(TenantPurgeStalledIntegrationEvent evt) =>
        TenantPurgeStalledConsumer.Handle(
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
            NullLogger<TenantPurgeStalledIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private static TenantPurgeStalledIntegrationEvent Stalled(Guid office) =>
        new()
        {
            EventId = Guid.Parse("70000000-0000-0000-0000-0000000000b1"),
            TenantId = office,
            OccurredOn = StalledAt,
            CorrelationId = "corr-stalled",
            OfficeTenantId = office,
            PurgeRunId = Guid.Parse("70000000-0000-0000-0000-0000000000b2"),
            Attempts = 3,
            PendingServices = ["Customer", "Documents"],
            StalledAtUtc = StalledAt,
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
                    && code == PlatformPermissions.SystemHealthRead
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
