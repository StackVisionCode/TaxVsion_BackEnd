using System.Collections.Concurrent;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Infrastructure.Scheduling;
using TaxVision.Signature.Tests.Architecture;
using Wolverine.Runtime;

namespace TaxVision.Signature.Tests.Scheduling;

/// <summary>
/// V2-F8-L02: los jobs de Signature registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> y la ruta de la auditoría del operador.
/// </summary>
public sealed class SignatureJobsRecordRunsTests(SignatureRoutingHostFactory factory)
    : IClassFixture<SignatureRoutingHostFactory>
{
    [Fact]
    public async Task Expiration_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime>(new StartedLifetime())
            .AddSingleton<IDistributedLock>(new HeldElsewhere())
            .BuildServiceProvider();
        var job = new ExpirationScheduler(provider, NullLogger<ExpirationScheduler>.Instance, recorder);

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ExpirationScheduler.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Expiration_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime>(new StartedLifetime())
            .BuildServiceProvider();
        var job = new ExpirationScheduler(provider, NullLogger<ExpirationScheduler>.Instance, recorder);

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Draft_retention_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime>(new StartedLifetime())
            .BuildServiceProvider();
        var job = new DraftRetentionScheduler(
            provider,
            Options.Create(new DraftRetentionSchedulerOptions { Enabled = false }),
            NullLogger<DraftRetentionScheduler>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(DraftRetentionScheduler.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public void The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("signature", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

        var routes = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText?.Trim('/'));
        Assert.Contains(PlatformOpsRoutes.Messaging, routes);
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
            SourceService = "signature",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task RunOnceAsync(BackgroundService job, RecordingRecorder recorder)
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    // Otra réplica tiene el candado: la vuelta termina sin trabajo.
    private sealed class HeldElsewhere : IDistributedLock, ILockHandle
    {
        public bool IsAcquired => false;
        public string Key => "held-elsewhere";

        public Task<ILockHandle> AcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult<ILockHandle>(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
}
