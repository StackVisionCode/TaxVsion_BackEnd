using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.FinancialInsights.Infrastructure.Customers;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using TaxVision.FinancialInsights.Infrastructure.Processing;
using TaxVision.FinancialInsights.Infrastructure.Tenants;
using TaxVision.FinancialInsights.Tests.Architecture;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Processing;

/// <summary>
/// V2-F8-L02: los jobs de Financial Insights registran cada vuelta con <see cref="IJobRunRecorder"/>, y el servicio
/// publica <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class FinancialInsightsJobsRecordRunsTests(FinancialInsightsRoutingHostFactory factory)
    : IClassFixture<FinancialInsightsRoutingHostFactory>
{
    [Fact]
    public async Task Customer_full_reconciliation_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s =>
        {
            s.AddOptions<CustomerDirectoryReconciliationOptions>();
            s.AddSingleton<IFinancialCustomerDirectoryClient>(new UnreachableCustomers());
            s.AddSingleton<ITenantContext>(new TestTenantContext(Guid.Empty));
            s.AddDbContext<FinancialInsightsDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
            s.AddScoped<ICorrelationContext, CorrelationContext>();
        });
        var job = new TenantCustomerFullReconciliationJob(
            provider,
            NullLogger<TenantCustomerFullReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(TenantCustomerFullReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Customer_full_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s => s.AddOptions<CustomerDirectoryReconciliationOptions>());
        var job = new TenantCustomerFullReconciliationJob(
            provider,
            NullLogger<TenantCustomerFullReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Customer_names_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s => s.AddOptions<CustomerDirectoryReconciliationOptions>());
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
    public async Task Entitlements_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s =>
            s.AddOptions<TenantEntitlementsReconciliationOptions>().Configure(o => o.StartupDelaySeconds = 0)
        );
        var job = new TenantEntitlementsReconciliationJob(
            provider,
            NullLogger<TenantEntitlementsReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(TenantEntitlementsReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Tenant_directory_reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(s => s.AddOptions<TenantDirectoryReconciliationOptions>());
        var job = new TenantDirectoryReconciliationJob(
            provider,
            NullLogger<TenantDirectoryReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(TenantDirectoryReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Ocr_worker_records_each_round()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider(_ => { });
        var job = new FinancialOcrWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new FinancialProcessingOptions()),
            Options.Create(new OpenAiFinancialOptions { ApiKey = "test-key" }),
            NullLogger<FinancialOcrWorker>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = recorder.Runs.First();
        Assert.Equal(FinancialOcrWorker.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("financialinsights", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("financialinsights", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    // Sin la dependencia del job registrada, la vuelta falla con InvalidOperationException.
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

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    private sealed class UnreachableCustomers : IFinancialCustomerDirectoryClient
    {
        public Task<RemoteCustomerPage?> ListAllAsync(int page, int size, CancellationToken ct = default) =>
            Task.FromResult<RemoteCustomerPage?>(null);

        public Task<RemoteCustomerPage?> ListActiveAsync(
            Guid tenantId,
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult<RemoteCustomerPage?>(null);
    }
}
