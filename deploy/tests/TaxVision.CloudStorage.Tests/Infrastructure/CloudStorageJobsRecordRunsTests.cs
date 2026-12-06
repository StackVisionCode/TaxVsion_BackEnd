using System.Collections.Concurrent;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Architecture;
using Wolverine.Runtime;

namespace TaxVision.CloudStorage.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: los jobs de CloudStorage registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> y la ruta de la auditoría del operador.
/// </summary>
public sealed class CloudStorageJobsRecordRunsTests(CloudStorageRoutingHostFactory factory)
    : IClassFixture<CloudStorageRoutingHostFactory>
{
    [Fact]
    public async Task File_source_claim_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        var databaseName = Guid.NewGuid().ToString();
        await using var provider = new ServiceCollection()
            .AddSingleton<ITenantContext>(new NoTenant())
            .AddDbContext<CloudStorageDbContext>(options => options.UseInMemoryDatabase(databaseName))
            .AddScoped<IFileObjectRepository, FileObjectRepository>()
            .BuildServiceProvider();

        Assert.True(await Job(provider, recorder).RunOnceSafeAsync(CancellationToken.None));

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(FileSourceClaimReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task File_source_claim_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection().BuildServiceProvider();

        Assert.False(await Job(provider, recorder).RunOnceSafeAsync(CancellationToken.None));

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public void The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("cloudstorage", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
            SourceService = "cloudstorage",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static FileSourceClaimReconciliationJob Job(IServiceProvider provider, IJobRunRecorder recorder) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StartedLifetime(),
            Options.Create(new FileSourceClaimOptions()),
            NullLogger<FileSourceClaimReconciliationJob>.Instance,
            recorder
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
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
