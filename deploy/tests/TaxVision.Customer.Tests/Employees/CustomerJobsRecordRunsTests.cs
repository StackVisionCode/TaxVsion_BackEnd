using System.Collections.Concurrent;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Infrastructure.Employees;
using TaxVision.Customer.Tests.Architecture;
using Wolverine.Runtime;

namespace TaxVision.Customer.Tests.Employees;

/// <summary>
/// V2-F8-L02: los jobs de Customer registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> y la ruta de la auditoría del operador.
/// </summary>
public sealed class CustomerJobsRecordRunsTests(CustomerRoutingHostFactory factory)
    : IClassFixture<CustomerRoutingHostFactory>
{
    [Fact]
    public async Task Employee_directory_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection()
            .AddSingleton<IAuthStaffDirectoryClient>(new SilentAuth())
            .BuildServiceProvider();

        await RunOnceAsync(Job(provider, recorder), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(EmployeeDirectoryReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Employee_directory_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        await using var provider = new ServiceCollection().BuildServiceProvider();

        await RunOnceAsync(Job(provider, recorder), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public void The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("customer", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
            SourceService = "customer",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static EmployeeDirectoryReconciliationJob Job(IServiceProvider provider, IJobRunRecorder recorder) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StartedLifetime(),
            Options.Create(new EmployeeDirectoryReconciliationOptions { Enabled = true }),
            NullLogger<EmployeeDirectoryReconciliationJob>.Instance,
            recorder
        );

    private static async Task RunOnceAsync(BackgroundService job, RecordingRecorder recorder)
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
    }

    // Auth no contesta: la pasada termina sin tocar nada.
    private sealed class SilentAuth : IAuthStaffDirectoryClient
    {
        public Task<RemoteStaffPage?> ListStaffAsync(int page, int size, CancellationToken ct = default) =>
            Task.FromResult<RemoteStaffPage?>(null);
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
