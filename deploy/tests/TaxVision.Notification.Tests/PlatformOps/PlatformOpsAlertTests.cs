using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.PlatformOps;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests.PlatformOps;

/// <summary>
/// Alertas de operación (decisión del dueño, V2-F8): outbox con mensajes de más de 15 min, mensajes en dead letters o
/// un job con 3 fallos seguidos. Correo y campana a los operadores con platform.system.health.read; como mucho una por
/// servicio y problema por hora.
/// </summary>
public sealed class PlatformOpsAlertTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 20, 0, TimeSpan.Zero);
    private static readonly PlatformOpsAlertOptions Options = new();

    [Fact]
    public void Detects_an_old_outbox_dead_letters_and_a_failing_job()
    {
        var status = Status(
            Messaging("reminder", outboxAgeSeconds: 16 * 60, deadLetters: 0),
            Messaging("tasks", outboxAgeSeconds: 60, deadLetters: 2),
            Messaging("notes", outboxAgeSeconds: 14 * 60, deadLetters: 0)
        ) with
        {
            Jobs = [Job("reminder", "reminder-retention", failures: 3), Job("tasks", "tasks-sweep", failures: 2)],
        };

        var alerts = PlatformOpsAlertRules.Evaluate(status, Options, Now);

        Assert.Equal(
            [
                ("reminder", PlatformOpsProblems.JobFailing),
                ("reminder", PlatformOpsProblems.OutboxStale),
                ("tasks", PlatformOpsProblems.DeadLetters),
            ],
            alerts.Select(a => (a.Service, a.Problem)).Order()
        );
        var job = alerts.Single(a => a.Problem == PlatformOpsProblems.JobFailing);
        Assert.Equal("reminder-retention", job.Job);
        Assert.Equal(3, job.Count);
        Assert.Equal(PlatformTenant.Id, job.TenantId);
    }

    [Fact]
    public void A_service_without_status_raises_nothing()
    {
        var status = Status(
            new PlatformServiceMessaging("calendar", "NotEnabled", null),
            new PlatformServiceMessaging("wallet", "Unavailable", null)
        );

        Assert.Empty(PlatformOpsAlertRules.Evaluate(status, Options, Now));
    }

    [Fact]
    public void The_alert_id_is_stable_within_the_hour()
    {
        var status = Status(Messaging("tasks", outboxAgeSeconds: 0, deadLetters: 1));

        var first = PlatformOpsAlertRules.Evaluate(status, Options, Now).Single();
        var sameHour = PlatformOpsAlertRules.Evaluate(status, Options, Now.AddMinutes(30)).Single();
        var nextHour = PlatformOpsAlertRules.Evaluate(status, Options, Now.AddMinutes(45)).Single();

        Assert.Equal(first.AlertId, sameHour.AlertId);
        Assert.NotEqual(first.AlertId, nextHour.AlertId);
    }

    [Fact]
    public async Task Sends_one_alert_per_service_and_problem_per_hour()
    {
        var throttle = new MemoryThrottle();
        var raised = new List<RaisePlatformOpsAlert>();
        var sweep = Sweep(Status(Messaging("tasks", 0, deadLetters: 2)), throttle, raised);

        await sweep.RunOnceAsync(CancellationToken.None);
        await sweep.RunOnceAsync(CancellationToken.None);

        var alert = Assert.Single(raised);
        Assert.Equal(("tasks", PlatformOpsProblems.DeadLetters), (alert.Service, alert.Problem));
        Assert.Equal(TimeSpan.FromMinutes(60), throttle.LastWindow);
    }

    [Fact]
    public async Task A_failed_dispatch_frees_the_hour_for_the_next_run()
    {
        var throttle = new MemoryThrottle();
        var raised = new List<RaisePlatformOpsAlert>();
        var fail = true;
        var sweep = new PlatformOpsAlertSweep(
            new FixedStatus(Status(Messaging("tasks", 0, deadLetters: 2))),
            throttle,
            (alert, _) =>
            {
                if (fail)
                    throw new InvalidOperationException("Scribe is down.");
                raised.Add(alert);
                return Task.CompletedTask;
            },
            Microsoft.Extensions.Options.Options.Create(Options),
            new FixedClock(Now),
            NullLogger<PlatformOpsAlertSweep>.Instance
        );

        await sweep.RunOnceAsync(CancellationToken.None);
        fail = false;
        await sweep.RunOnceAsync(CancellationToken.None);

        Assert.Single(raised);
    }

    [Fact]
    public async Task No_status_from_the_gateway_raises_nothing()
    {
        var raised = new List<RaisePlatformOpsAlert>();

        await Sweep(null, new MemoryThrottle(), raised).RunOnceAsync(CancellationToken.None);

        Assert.Empty(raised);
    }

    [Fact]
    public async Task Handler_mails_and_rings_the_operators_with_the_health_permission()
    {
        var context = new HandlerContext();
        var alert = PlatformOpsAlertRules
            .Evaluate(Status(Messaging("tasks", 20 * 60, deadLetters: 0)), Options, Now)
            .Single();

        await context.HandleAsync(alert);

        Assert.Equal(["ops@taxoffix.test"], context.Gateway.Queued.Select(r => r.To));
        Assert.Equal(PlatformTenant.Id, context.Gateway.Queued[0].TenantId);
        var render = Assert.Single(context.Scribe.Renders);
        Assert.Equal(RaisePlatformOpsAlertHandler.EmailEventKey, render.EventKey);
        Assert.Equal("tasks", render.Variables["service"]);
        Assert.Equal(PlatformOpsProblems.OutboxStale, render.Variables["problem"]);
        Assert.Equal(20L, render.Variables["age_minutes"]);
        Assert.Equal("http://console.test", render.Variables["console_url"]);
        var bell = Assert.Single(context.InAppRows);
        Assert.Equal(NotificationKinds.PlatformOpsAlert, bell.Kind);
        Assert.Equal(HandlerContext.Operator, bell.RecipientUserId);
        Assert.Equal("tasks", bell.Params["service"]);
        Assert.Equal(PlatformPermissions.SystemHealthRead, context.AskedPermission);
    }

    [Fact]
    public void Catalog_declares_a_mandatory_alert_in_both_languages()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.PlatformOpsAlert);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.Email));
        Assert.Contains(NotificationChannel.InApp, entry.AllowedChannels);
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.PlatformOpsAlert, "en", out _));
        Assert.True(NotificationCopyCatalog.TryGet(NotificationKinds.PlatformOpsAlert, "es", out _));
    }

    private static PlatformOpsAlertSweep Sweep(
        PlatformStatus? status,
        MemoryThrottle throttle,
        List<RaisePlatformOpsAlert> raised
    ) =>
        new(
            new FixedStatus(status),
            throttle,
            (alert, _) =>
            {
                raised.Add(alert);
                return Task.CompletedTask;
            },
            Microsoft.Extensions.Options.Options.Create(Options),
            new FixedClock(Now),
            NullLogger<PlatformOpsAlertSweep>.Instance
        );

    private static PlatformStatus Status(params PlatformServiceMessaging[] services) => new(services, []);

    private static PlatformServiceMessaging Messaging(string service, long outboxAgeSeconds, int deadLetters) =>
        new(
            service,
            "Ok",
            new MessagingStatusResponse(
                service,
                Now,
                new MessageQueueStatus(outboxAgeSeconds > 0 ? 4 : 0, outboxAgeSeconds > 0 ? outboxAgeSeconds : null),
                new MessageQueueStatus(0, null),
                0,
                new MessageQueueStatus(deadLetters, deadLetters > 0 ? 300 : null),
                [],
                []
            )
        );

    private static JobRunSnapshot Job(string service, string job, int failures) =>
        new(service, job, Now, Now, 10, JobRunOutcome.Failed, "System.TimeoutException", failures, null);

    private sealed class FixedStatus(PlatformStatus? status) : IPlatformStatusClient
    {
        public Task<PlatformStatus?> ReadAsync(CancellationToken ct) => Task.FromResult(status);
    }

    private sealed class MemoryThrottle : IPlatformOpsAlertThrottle
    {
        private readonly HashSet<string> _held = [];

        public TimeSpan LastWindow { get; private set; }

        public Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct)
        {
            LastWindow = window;
            return Task.FromResult(_held.Add($"{service}:{problem}"));
        }

        public Task ReleaseAsync(string service, string problem, CancellationToken ct)
        {
            _held.Remove($"{service}:{problem}");
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class HandlerContext
    {
        public static readonly Guid Operator = Guid.Parse("11111111-1111-4111-8111-1111111111a1");

        private readonly NotificationDispatcherHarness _dispatcher;

        public HandlerContext() => _dispatcher = new(emailGateway: Gateway);

        public RecordingEmailGateway Gateway { get; } = new();
        public RecordingScribeRenderClient Scribe { get; } = new();
        public string? AskedPermission { get; private set; }

        public IReadOnlyList<InAppNotificationRequestedIntegrationEvent> InAppRows =>
            _dispatcher.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>().ToArray();

        public Task HandleAsync(RaisePlatformOpsAlert alert) =>
            RaisePlatformOpsAlertHandler.Handle(
                alert,
                _dispatcher.Dispatcher,
                new OperatorResolver(this),
                new OperatorEmails(),
                Scribe,
                FixedRecipientLocale.English,
                Microsoft.Extensions.Options.Options.Create(
                    new PortalOptions { PlatformConsoleBaseUrl = "http://console.test/" }
                ),
                TestPlatform.Settings,
                new PassThroughCorrelation(),
                NullLogger<RaisePlatformOpsAlert>.Instance,
                CancellationToken.None
            );

        private sealed class OperatorResolver(HandlerContext context) : IRecipientResolver
        {
            public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
                Task.FromResult<IReadOnlyList<Guid>>([]);

            public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
                NotificationAudience audience,
                RecipientValidation validation,
                CancellationToken ct = default
            )
            {
                if (audience is ByPermission { TenantId: var tenant, PermissionCode: var code })
                {
                    context.AskedPermission = code;
                    if (tenant == PlatformTenant.Id && code == PlatformPermissions.SystemHealthRead)
                        return Task.FromResult(Result.Success<IReadOnlyList<Guid>>([Operator]));
                }
                return Task.FromResult(Result.Success<IReadOnlyList<Guid>>([]));
            }
        }

        private sealed class OperatorEmails : IUserEmailResolver
        {
            public Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
                Task.FromResult<string?>(
                    tenantId == PlatformTenant.Id && userId == Operator ? "ops@taxoffix.test" : null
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
}
