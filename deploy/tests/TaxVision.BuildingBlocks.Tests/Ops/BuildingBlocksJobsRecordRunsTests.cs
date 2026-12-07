using System.Collections.Concurrent;
using System.Net;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.TenantTimeZones;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Ops;

/// <summary>
/// Las reconciliaciones compartidas de BuildingBlocks registran cada vuelta si el servicio encendió el registro de
/// corridas (<see cref="IJobRunRecorder"/> en DI); sin él corren igual que antes. Una vuelta que no terminó porque la
/// dependencia no respondió cuenta como fallo.
/// </summary>
public sealed class BuildingBlocksJobsRecordRunsTests
{
    private const string Incomplete = "JobRun.Incomplete";

    [Fact]
    public async Task Customer_assignment_reconciliation_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        var client = new AssignmentsClient(new CustomerAssignmentsReconPage([], HasMore: false));
        using var provider = CustomerAssignmentServices(client, recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<CustomerAssignmentReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal("customer-assignment-reconciliation", run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
        Assert.Null(run.ErrorCode);
    }

    [Fact]
    public async Task Customer_assignment_reconciliation_records_an_unreachable_customer_as_failed()
    {
        var recorder = new RecordingRecorder();
        using var provider = CustomerAssignmentServices(new AssignmentsClient(page: null), recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<CustomerAssignmentReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(Incomplete, run.ErrorCode);
    }

    [Fact]
    public async Task Customer_assignment_reconciliation_records_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = CustomerAssignmentServices(client: null, recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<CustomerAssignmentReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Customer_assignment_reconciliation_without_recorder_runs_as_before()
    {
        var client = new AssignmentsClient(new CustomerAssignmentsReconPage([], HasMore: false));
        using var provider = CustomerAssignmentServices(client, recorder: null);

        await RunOnceAsync(
            ActivatorUtilities.CreateInstance<CustomerAssignmentReconciliationJob>(provider),
            () => client.Calls > 0
        );

        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task Tenant_time_zone_reconciliation_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = TimeZoneServices(new ZoneClient([]), recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<TenantTimeZoneReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal("tenant-timezone-reconciliation", run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Tenant_time_zone_reconciliation_records_an_unreachable_tenant_as_failed()
    {
        var recorder = new RecordingRecorder();
        using var provider = TimeZoneServices(new ZoneClient(null), recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<TenantTimeZoneReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(Incomplete, run.ErrorCode);
    }

    [Fact]
    public async Task Tenant_time_zone_reconciliation_records_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = TimeZoneServices(client: null, recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<TenantTimeZoneReconciliationJob>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Tenant_time_zone_reconciliation_without_recorder_runs_as_before()
    {
        var client = new ZoneClient([]);
        using var provider = TimeZoneServices(client, recorder: null);

        await RunOnceAsync(
            ActivatorUtilities.CreateInstance<TenantTimeZoneReconciliationJob>(provider),
            () => client.Calls > 0
        );

        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task Platform_settings_refresh_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = PlatformSettingsServices(new StubHandler(HttpStatusCode.OK, SettingsJson), recorder);

        await RunOnceAsync(ActivatorUtilities.CreateInstance<PlatformSettingsRefreshService>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal("platform-settings-refresh", run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
        Assert.Equal(4, provider.GetRequiredService<PlatformSettingsProvider>().Current.Version);
    }

    [Fact]
    public async Task Platform_settings_refresh_records_an_unreachable_tenant_as_failed()
    {
        var recorder = new RecordingRecorder();
        using var provider = PlatformSettingsServices(
            new StubHandler(HttpStatusCode.ServiceUnavailable, "{}"),
            recorder
        );

        await RunOnceAsync(ActivatorUtilities.CreateInstance<PlatformSettingsRefreshService>(provider), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(Incomplete, run.ErrorCode);
    }

    [Fact]
    public async Task Platform_settings_refresh_without_recorder_applies_the_version_as_before()
    {
        var handler = new StubHandler(HttpStatusCode.OK, SettingsJson);
        using var provider = PlatformSettingsServices(handler, recorder: null);
        var settings = provider.GetRequiredService<PlatformSettingsProvider>();

        await RunOnceAsync(
            ActivatorUtilities.CreateInstance<PlatformSettingsRefreshService>(provider),
            () => settings.Current.Version == 4
        );

        Assert.Equal(4, settings.Current.Version);
        Assert.Equal(1, handler.Calls);
    }

    private const string SettingsJson = """
        {"version":4,"brandName":"TaxOffix","legalName":"TaxOffix LLC","baseDomain":"taxoffix.io",
         "apiHost":"api.taxoffix.io","supportEmail":"support@taxoffix.io","billingEmail":"billing@taxoffix.io"}
        """;

    private static ServiceProvider CustomerAssignmentServices(
        ICustomerAssignmentsReconciliationClient? client,
        IJobRunRecorder? recorder
    )
    {
        var services = BaseServices(recorder);
        services.AddSingleton(Options.Create(new CustomerVisibilityReconciliationOptions()));
        if (client is not null)
            services.AddSingleton(client);
        services.AddSingleton<ICustomerAssignmentProjectionStore>(new UnusedProjectionStore());
        return services.BuildServiceProvider();
    }

    private static ServiceProvider TimeZoneServices(ITenantDirectoryZoneClient? client, IJobRunRecorder? recorder)
    {
        var services = BaseServices(recorder);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new TenantTimeZoneReconciliationOptions()));
        if (client is not null)
            services.AddSingleton(client);
        services.AddSingleton<ITenantTimeZoneStore>(new UnusedZoneStore());
        services.AddSingleton<ITenantTimeZoneResolver>(new UnusedZoneResolver());
        return services.BuildServiceProvider();
    }

    private static ServiceProvider PlatformSettingsServices(StubHandler handler, IJobRunRecorder? recorder)
    {
        var services = BaseServices(recorder);
        var options = Options.Create(new PlatformSettingsOptions { TenantBaseUrl = "http://tenant-api:8080/" });
        services.AddSingleton(options);
        services.AddSingleton(new PlatformSettingsProvider(options));
        services.AddSingleton<IHttpClientFactory>(new StubHttpClientFactory(handler));
        return services.BuildServiceProvider();
    }

    private static ServiceCollection BaseServices(IJobRunRecorder? recorder)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostApplicationLifetime>(new StartedLifetime());
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<ICorrelationContext, CorrelationContext>();
        services.AddSingleton<IUnitOfWork>(new NoopUnitOfWork());
        if (recorder is not null)
            services.AddSingleton(recorder);
        return services;
    }

    private static Task RunOnceAsync(BackgroundService job, RecordingRecorder recorder) =>
        RunOnceAsync(job, () => !recorder.Runs.IsEmpty);

    private static async Task RunOnceAsync(BackgroundService job, Func<bool> done)
    {
        await job.StartAsync(CancellationToken.None);
        // Margen amplio: con todo el gate en paralelo el job tarda en conseguir un hilo. Sale en cuanto termina.
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!done() && DateTime.UtcNow < deadline)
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

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    private sealed class NoopUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class AssignmentsClient(CustomerAssignmentsReconPage? page)
        : ICustomerAssignmentsReconciliationClient
    {
        private int _calls;
        public int Calls => _calls;

        public Task<CustomerAssignmentsReconPage?> ListPageAsync(int page1, int size, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(page);
        }
    }

    private sealed class UnusedProjectionStore : ICustomerAssignmentProjectionStore
    {
        public Task<DateTime?> GetVersionAsync(Guid tenantId, Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<DateTime?>(null);

        public Task<bool> IsAnyAssignedToUserAsync(
            Guid tenantId,
            Guid userId,
            IReadOnlyCollection<Guid> customerIds,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> GetAssignedCustomerIdsAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> GetAssignedUserIdsAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task ReplaceAsync(
            Guid tenantId,
            Guid customerId,
            IReadOnlyCollection<Guid> userIds,
            DateTime version,
            CancellationToken ct = default
        ) => Task.CompletedTask;
    }

    private sealed class ZoneClient(IReadOnlyList<TenantDirectoryZone>? offices) : ITenantDirectoryZoneClient
    {
        private int _calls;
        public int Calls => _calls;

        public Task<IReadOnlyList<TenantDirectoryZone>?> ListPageAsync(
            int page,
            int size,
            CancellationToken ct = default
        )
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(offices);
        }
    }

    private sealed class UnusedZoneStore : ITenantTimeZoneStore
    {
        public Task<TenantTimeZoneProjection?> FindAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantTimeZoneProjection?>(null);

        public Task<string?> GetTimeZoneIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task AddAsync(TenantTimeZoneProjection projection, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class UnusedZoneResolver : ITenantTimeZoneResolver
    {
        public Task<global::BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public void Forget(Guid tenantId) { }
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(
                new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
            );
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
