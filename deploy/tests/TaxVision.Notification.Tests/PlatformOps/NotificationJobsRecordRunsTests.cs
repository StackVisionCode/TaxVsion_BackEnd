using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Notification.Application.PlatformOps;
using TaxVision.Notification.Infrastructure.Directory;
using TaxVision.Notification.Infrastructure.PlatformOps;
using TaxVision.Notification.Infrastructure.Reconciliation;
using TaxVision.Notification.Infrastructure.Retention;
using TaxVision.Notification.Tests.Architecture;
using Wolverine.Runtime;

namespace TaxVision.Notification.Tests.PlatformOps;

/// <summary>
/// V2-F8-L02: los jobs de Notification registran cada vuelta con <see cref="IJobRunRecorder"/>, y el servicio publica
/// <c>internal/ops/messaging</c> (solo token de servicio) y la ruta de la auditoría del operador.
/// </summary>
public sealed class NotificationJobsRecordRunsTests(NotificationRoutingHostFactory factory)
    : IClassFixture<NotificationRoutingHostFactory>
{
    [Fact]
    public async Task Retention_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        var job = Retention(recorder, new FixedLock(null));

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(NotificationRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Retention_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        var job = Retention(recorder, new FixedLock(new InvalidOperationException("redis down")));

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Demo_prospect_retention_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(_ => { });
        var job = new DemoProspectSendRetentionJob(
            provider,
            Options.Create(new NotificationRetentionOptions()),
            TimeProvider.System,
            NullLogger<DemoProspectSendRetentionJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        // Sin el purgador registrado, la vuelta falla y queda registrada igual.
        var run = Assert.Single(recorder.Runs);
        Assert.Equal(DemoProspectSendRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Customer_directory_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s => s.AddOptions<NotificationCustomerClientOptions>());
        var job = new CustomerDirectoryReconciliationJob(
            provider,
            NullLogger<CustomerDirectoryReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(CustomerDirectoryReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Recipient_projection_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s => s.AddOptions<RecipientProjectionReconciliationOptions>());
        var job = new RecipientProjectionReconciliationJob(
            provider,
            NullLogger<RecipientProjectionReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(RecipientProjectionReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Platform_ops_alert_monitor_records_each_round()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s =>
        {
            s.AddSingleton<IPlatformStatusClient>(new NoStatus());
            s.AddSingleton<IPlatformOpsAlertThrottle>(new NoThrottle());
        });
        var job = new PlatformOpsAlertMonitor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PlatformOpsAlertOptions { IntervalMinutes = 1 }),
            new FastClock(),
            NullLogger<PlatformOpsAlertMonitor>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = recorder.Runs.First();
        Assert.Equal(PlatformOpsAlertMonitor.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("notification", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("Jwt:Secret", secret));
        var client = host.CreateClient();

        var anonymous = await client.GetAsync("/internal/ops/messaging");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var asOffice = Get(Token(secret, "TenantAdmin"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(asOffice)).StatusCode);

        using var asService = Get(Token(secret, "Service"));
        var status = await client.SendAsync(asService);
        Assert.True(status.IsSuccessStatusCode, $"{status.StatusCode}: {await status.Content.ReadAsStringAsync()}");
        Assert.Equal("notification", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    [Fact]
    public void Operator_audit_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new PlatformOperatorActionRecordedIntegrationEvent
        {
            OperatorUserId = Guid.NewGuid(),
            Action = PlatformOpsAuditActions.DeadLetterReplay,
            ResourceType = PlatformOpsAuditActions.DeadLetterResource,
            ResourceId = Guid.NewGuid().ToString(),
            Outcome = PlatformOperatorActionOutcomes.Succeeded,
            SourceService = "notification",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static NotificationRetentionJob Retention(
        IJobRunRecorder recorder,
        INotificationRetentionLock retentionLock
    )
    {
        var provider = Provider(_ => { });
        return new NotificationRetentionJob(
            provider,
            retentionLock,
            Options.Create(new NotificationRetentionOptions()),
            TimeProvider.System,
            NullLogger<NotificationRetentionJob>.Instance,
            recorder
        );
    }

    // Sin el cliente remoto registrado, la vuelta falla con InvalidOperationException.
    private static ServiceProvider Provider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostApplicationLifetime>(new StartedLifetime());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        configure(services);
        return services.BuildServiceProvider();
    }

    private static HttpRequestMessage Get(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/internal/ops/messaging");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static string Token(string secret, string actorType)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var token = new JwtSecurityToken(
            issuer: "TaxVision.Auth",
            audience: "TaxVision.Services",
            claims:
            [
                new Claim("actor_type", actorType),
                new Claim("tenant_id", Guid.NewGuid().ToString()),
                new Claim("sub", Guid.NewGuid().ToString()),
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task RunOnceAsync(BackgroundService job, RecordingRecorder recorder)
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
    }

    private sealed class RecordingRecorder : IJobRunRecorder
    {
        public ConcurrentQueue<(string Job, JobRunOutcome Outcome, string? ErrorCode)> Runs { get; } = new();

        public Task RecordAsync(
            string job,
            DateTimeOffset startedAtUtc,
            JobRunOutcome outcome,
            string? errorCode,
            CancellationToken ct = default
        )
        {
            Runs.Enqueue((job, outcome, errorCode));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedLock(Exception? failure) : INotificationRetentionLock
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(TimeSpan expiry, CancellationToken ct) =>
            failure is null ? Task.FromResult<IAsyncDisposable?>(null) : Task.FromException<IAsyncDisposable?>(failure);
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    private sealed class NoStatus : IPlatformStatusClient
    {
        public Task<PlatformStatus?> ReadAsync(CancellationToken ct) => Task.FromResult<PlatformStatus?>(null);
    }

    private sealed class NoThrottle : IPlatformOpsAlertThrottle
    {
        public Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct) =>
            Task.FromResult(false);

        public Task ReleaseAsync(string service, string problem, CancellationToken ct) => Task.CompletedTask;
    }

    // El PeriodicTimer del monitor late en milisegundos en vez de minutos.
    private sealed class FastClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new FastTimer(System.CreateTimer(callback, state, Shrink(dueTime), Shrink(period)));

        private static TimeSpan Shrink(TimeSpan value) =>
            value == Timeout.InfiniteTimeSpan ? value : TimeSpan.FromMilliseconds(10);

        private sealed class FastTimer(ITimer inner) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(Shrink(dueTime), Shrink(period));

            public void Dispose() => inner.Dispose();

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }
}
