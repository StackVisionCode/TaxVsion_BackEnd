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
/// un job con 3 fallos seguidos. Correo y campana a los operadores con platform.system.health.read: un solo aviso con
/// todo lo pendiente, una vez al día, y otro si aparece algo nuevo (nunca más de uno por hora).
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

        var alerts = PlatformOpsAlertRules.Evaluate(status, Options);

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
    }

    [Fact]
    public void A_service_without_status_raises_nothing()
    {
        var status = Status(
            new PlatformServiceMessaging("calendar", "NotEnabled", null),
            new PlatformServiceMessaging("wallet", "Unavailable", null)
        );

        Assert.Empty(PlatformOpsAlertRules.Evaluate(status, Options));
    }

    [Fact]
    public void The_alert_id_is_stable_for_the_same_problems_on_the_same_day()
    {
        var one = PlatformOpsAlertRules.Evaluate(Status(Messaging("tasks", 0, 1)), Options);
        var two = PlatformOpsAlertRules.Evaluate(Status(Messaging("tasks", 0, 5), Messaging("notes", 0, 1)), Options);

        var first = PlatformOpsAlertRules.Digest(one, Options, Now).AlertId;

        Assert.Equal(first, PlatformOpsAlertRules.Digest(one, Options, Now.AddHours(3)).AlertId);
        Assert.NotEqual(first, PlatformOpsAlertRules.Digest(one, Options, Now.AddDays(1)).AlertId);
        Assert.NotEqual(first, PlatformOpsAlertRules.Digest(two, Options, Now).AlertId);
    }

    [Fact]
    public async Task Several_problems_travel_in_a_single_alert()
    {
        var run = new Run(Status(Messaging("billing", 0, 2), Messaging("documents", 20 * 60, 3)));

        await run.RoundAsync();

        var alert = Assert.Single(run.Raised);
        Assert.Equal(PlatformTenant.Id, alert.TenantId);
        Assert.Equal(
            [
                ("billing", PlatformOpsProblems.DeadLetters),
                ("documents", PlatformOpsProblems.DeadLetters),
                ("documents", PlatformOpsProblems.OutboxStale),
            ],
            alert.Issues.Select(i => (i.Service, i.Problem)).Order()
        );
    }

    [Fact]
    public async Task The_same_problems_are_reminded_once_a_day()
    {
        var run = new Run(Status(Messaging("billing", 0, 2), Messaging("documents", 0, 3)));

        await run.RunForAsync(TimeSpan.FromDays(3));

        Assert.Equal(3, run.Raised.Count);
    }

    [Fact]
    public async Task A_new_problem_is_reported_at_once_and_joins_the_daily_reminder()
    {
        var run = new Run(Status(Messaging("billing", 0, 2)));
        await run.RunForAsync(TimeSpan.FromHours(6));
        run.Status = Status(Messaging("billing", 0, 2), Messaging("documents", 0, 3));

        await run.RoundAsync();

        Assert.Equal(2, run.Raised.Count);
        Assert.Equal(["billing", "documents"], run.Raised[1].Issues.Select(i => i.Service).Order());

        // Los dos quedan en la misma ventana: un recordatorio al día, no dos.
        await run.RunForAsync(TimeSpan.FromDays(1));
        await run.RunForAsync(TimeSpan.FromHours(12));
        Assert.Equal(3, run.Raised.Count);
    }

    [Fact]
    public async Task Problems_that_keep_appearing_send_at_most_one_alert_per_hour()
    {
        var run = new Run(Status(Messaging("billing", 0, 2)));
        await run.RoundAsync();
        run.Clock.Advance(TimeSpan.FromMinutes(5));
        run.Status = Status(Messaging("billing", 0, 2), Messaging("documents", 0, 3));
        await run.RoundAsync();
        run.Clock.Advance(TimeSpan.FromMinutes(5));
        run.Status = Status(Messaging("billing", 0, 2), Messaging("documents", 0, 3), Messaging("tasks", 0, 1));
        await run.RoundAsync();

        Assert.Single(run.Raised);

        run.Clock.Advance(TimeSpan.FromHours(1));
        await run.RoundAsync();

        Assert.Equal(2, run.Raised.Count);
        Assert.Equal(3, run.Raised[1].Issues.Count);
    }

    [Fact]
    public async Task A_failed_dispatch_is_retried_on_the_next_round()
    {
        var run = new Run(Status(Messaging("tasks", 0, deadLetters: 2))) { Fail = true };

        await run.RoundAsync();
        run.Fail = false;
        await run.RoundAsync();

        Assert.Single(run.Raised);
    }

    [Fact]
    public async Task No_status_from_the_gateway_raises_nothing()
    {
        var run = new Run(null);

        await run.RoundAsync();

        Assert.Empty(run.Raised);
    }

    [Fact]
    public async Task Handler_mails_and_rings_the_operators_with_the_health_permission()
    {
        var context = new HandlerContext();
        var alert = Digest(Messaging("tasks", 20 * 60, deadLetters: 0));

        await context.HandleAsync(alert);

        Assert.Equal(["ops@taxoffix.test"], context.Gateway.Queued.Select(r => r.To));
        Assert.Equal(PlatformTenant.Id, context.Gateway.Queued[0].TenantId);
        var render = Assert.Single(context.Scribe.Renders);
        Assert.Equal(RaisePlatformOpsAlertHandler.EmailEventKey, render.EventKey);
        Assert.Equal("tasks", render.Variables["service"]);
        var issue = Assert.Single(Issues(render.Variables));
        Assert.Equal("tasks", issue["service"]);
        Assert.Equal(PlatformOpsProblems.OutboxStale, issue["problem"]);
        Assert.Equal(20L, issue["age_minutes"]);
        Assert.Equal("http://console.test", render.Variables["console_url"]);
        var bell = Assert.Single(context.InAppRows);
        Assert.Equal(NotificationKinds.PlatformOpsAlert, bell.Kind);
        Assert.Equal(HandlerContext.Operator, bell.RecipientUserId);
        Assert.Equal("tasks", bell.Params["service"]);
        Assert.Equal(PlatformPermissions.SystemHealthRead, context.AskedPermission);
    }

    [Fact]
    public async Task Several_services_make_one_email_and_one_bell_per_operator()
    {
        var context = new HandlerContext();

        await context.HandleAsync(
            Digest(Messaging("billing", 20 * 60, 2), Messaging("documents", 0, 3), Messaging("tasks", 0, 1))
        );

        Assert.Single(context.Gateway.Queued);
        var render = Assert.Single(context.Scribe.Renders);
        Assert.Equal("billing +2", render.Variables["service"]);
        Assert.Equal(4, Issues(render.Variables).Count);
        Assert.Equal("billing +2", Assert.Single(context.InAppRows).Params["service"]);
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

    private static RaisePlatformOpsAlert Digest(params PlatformServiceMessaging[] services) =>
        PlatformOpsAlertRules.Digest(PlatformOpsAlertRules.Evaluate(Status(services), Options), Options, Now);

    private static IReadOnlyList<Dictionary<string, object?>> Issues(IReadOnlyDictionary<string, object?> variables) =>
        Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(variables["issues"]);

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

    /// <summary>El monitor con su reloj: cada vuelta lee <see cref="Status"/> y anota lo que se mandó.</summary>
    private sealed class Run(PlatformStatus? status) : IPlatformStatusClient
    {
        private MemoryThrottle? _throttle;

        public PlatformStatus? Status { get; set; } = status;
        public bool Fail { get; set; }
        public MovingClock Clock { get; } = new(Now);
        public List<RaisePlatformOpsAlert> Raised { get; } = [];

        public Task<PlatformStatus?> ReadAsync(CancellationToken ct) => Task.FromResult(Status);

        public Task RoundAsync() =>
            new PlatformOpsAlertSweep(
                this,
                _throttle ??= new MemoryThrottle(Clock),
                (alert, _) =>
                {
                    if (Fail)
                        throw new InvalidOperationException("Scribe is down.");
                    Raised.Add(alert);
                    return Task.CompletedTask;
                },
                Microsoft.Extensions.Options.Options.Create(Options),
                Clock,
                NullLogger<PlatformOpsAlertSweep>.Instance
            ).RunOnceAsync(CancellationToken.None);

        /// <summary>Una vuelta cada cinco minutos, como en producción.</summary>
        public async Task RunForAsync(TimeSpan time)
        {
            for (var end = Clock.GetUtcNow() + time; Clock.GetUtcNow() < end; Clock.Advance(TimeSpan.FromMinutes(5)))
                await RoundAsync();
        }
    }

    private sealed class MemoryThrottle(TimeProvider clock) : IPlatformOpsAlertThrottle
    {
        private readonly Dictionary<string, DateTimeOffset> _until = [];

        public Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct)
        {
            var key = $"{service}:{problem}";
            if (_until.TryGetValue(key, out var until) && until > clock.GetUtcNow())
                return Task.FromResult(false);
            _until[key] = clock.GetUtcNow() + window;
            return Task.FromResult(true);
        }

        public Task ReleaseAsync(string service, string problem, CancellationToken ct)
        {
            _until.Remove($"{service}:{problem}");
            return Task.CompletedTask;
        }
    }

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan time) => _now += time;

        public override DateTimeOffset GetUtcNow() => _now;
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
