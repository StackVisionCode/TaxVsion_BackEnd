using System.Collections.Concurrent;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Infrastructure.Jobs;
using TaxVision.Sms.Infrastructure.Locking;
using TaxVision.Sms.Tests.Architecture;
using Wolverine.Runtime;

namespace TaxVision.Sms.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: los jobs de Sms registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> y la ruta de la auditoría del operador.
/// </summary>
public sealed class SmsJobsRecordRunsTests(SmsRoutingHostFactory factory) : IClassFixture<SmsRoutingHostFactory>
{
    [Fact]
    public async Task Status_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection().BuildServiceProvider();

        await Job(provider, new FixedLock(null), recorder)
            .TickAsync(new SmsReconciliationOptions(), CancellationToken.None);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(SmsStatusReconciliationService.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Status_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var job = Job(provider, new FixedLock(new NoLease()), recorder);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            job.TickAsync(new SmsReconciliationOptions(), CancellationToken.None)
        );

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public void The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("sms", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
            SourceService = "sms",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static SmsStatusReconciliationService Job(
        IServiceProvider provider,
        IJobLeaderLock leaderLock,
        IJobRunRecorder recorder
    ) =>
        new(
            provider,
            leaderLock,
            Options.Create(new SmsOptions()),
            NullLogger<SmsStatusReconciliationService>.Instance,
            recorder
        );

    private sealed class FixedLock(IAsyncDisposable? lease) : IJobLeaderLock
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl) => Task.FromResult(lease);
    }

    private sealed class NoLease : IAsyncDisposable
    {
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
