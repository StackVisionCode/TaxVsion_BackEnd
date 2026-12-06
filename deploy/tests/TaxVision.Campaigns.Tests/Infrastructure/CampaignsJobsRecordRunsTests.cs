using System.Collections.Concurrent;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Infrastructure.Jobs;
using TaxVision.Campaigns.Tests.Architecture;
using TaxVision.Campaigns.Tests.Fakes;
using Wolverine;
using Wolverine.Runtime;

namespace TaxVision.Campaigns.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: los jobs de Campaigns registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> y la ruta de la auditoría del operador.
/// </summary>
public sealed class CampaignsJobsRecordRunsTests(CampaignsRoutingHostFactory factory)
    : IClassFixture<CampaignsRoutingHostFactory>
{
    [Fact]
    public async Task Run_sweep_records_each_run_and_its_quota_maintenance()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection()
            .AddSingleton<ICampaignRunRepository>(new FakeCampaignRunRepository())
            .AddSingleton<IMessageBus>(new FakeMessageBus())
            .AddSingleton<IFreeChannelQuotaUsageReader>(new NoUsage())
            .BuildServiceProvider();

        await RunOnceAsync(Job(provider, recorder), recorder);

        var runs = recorder.Runs.ToDictionary(run => run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, runs[CampaignRunSweepJob.JobName].Outcome);
        Assert.Equal(JobRunOutcome.Succeeded, runs[CampaignRunSweepJob.QuotaMaintenanceJobName].Outcome);
    }

    [Fact]
    public async Task Run_sweep_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection().BuildServiceProvider();

        await RunOnceAsync(Job(provider, recorder), recorder);

        var runs = recorder.Runs.ToDictionary(run => run.Job);
        Assert.Equal(JobRunOutcome.Failed, runs[CampaignRunSweepJob.JobName].Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, runs[CampaignRunSweepJob.JobName].ErrorCode);
        Assert.Equal(JobRunOutcome.Failed, runs[CampaignRunSweepJob.QuotaMaintenanceJobName].Outcome);
    }

    [Fact]
    public void The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("campaigns", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
            SourceService = "campaigns",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    // Solo retomar los Created: el barrido de Dispatching depende de la DLQ y queda fuera.
    private static CampaignRunSweepJob Job(IServiceProvider provider, IJobRunRecorder recorder) =>
        new(
            provider,
            new StaticOptionsMonitor(new CampaignRunSweepOptions { Enabled = false, ResumeCreatedEnabled = true }),
            NullLogger<CampaignRunSweepJob>.Instance,
            recorder
        );

    private static async Task RunOnceAsync(CampaignRunSweepJob job, RecordingRecorder recorder)
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
    }

    private sealed class NoUsage : IFreeChannelQuotaUsageReader
    {
        public Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(
            DateTime nowUtc,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);
    }

    private sealed class StaticOptionsMonitor(CampaignRunSweepOptions value) : IOptionsMonitor<CampaignRunSweepOptions>
    {
        public CampaignRunSweepOptions CurrentValue => value;

        public CampaignRunSweepOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<CampaignRunSweepOptions, string?> listener) => null;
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
