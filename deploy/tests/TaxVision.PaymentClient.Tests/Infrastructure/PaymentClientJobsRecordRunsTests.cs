using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using TaxVision.PaymentClient.Infrastructure.Scheduling;
using TaxVision.PaymentClient.Tests.Architecture;

namespace TaxVision.PaymentClient.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: la base <see cref="PeriodicPaymentClientJob"/> registra cada vuelta de los cinco jobs con
/// <see cref="IJobRunRecorder"/>, y el servicio publica <c>internal/ops/messaging</c> solo para tokens de servicio.
/// </summary>
public sealed class PaymentClientJobsRecordRunsTests(PaymentClientRoutingHostFactory factory)
    : IClassFixture<PaymentClientRoutingHostFactory>
{
    [Fact]
    public async Task Periodic_jobs_record_each_run()
    {
        var recorder = new RecordingRecorder();
        using var services = Services(recorder);

        await RunOnceAsync(new ScriptedJob(services, new AlwaysAcquiredLock(), () => Task.CompletedTask), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ScriptedJob.Name, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Periodic_jobs_record_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var services = Services(recorder);

        await RunOnceAsync(
            new ScriptedJob(services, new AlwaysAcquiredLock(), () => throw new InvalidOperationException("boom")),
            recorder
        );

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task A_tick_without_the_lock_is_not_recorded()
    {
        var recorder = new RecordingRecorder();
        using var services = Services(recorder);
        var job = new ScriptedJob(services, new NeverAcquiredLock(), () => Task.CompletedTask);

        await job.StartAsync(CancellationToken.None);
        await Task.Delay(200);
        await job.StopAsync(CancellationToken.None);

        Assert.Empty(recorder.Runs);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("paymentclient", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("paymentclient", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    private static ServiceProvider Services(RecordingRecorder recorder) =>
        new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime, StartedLifetime>()
            .AddSingleton<IJobRunRecorder>(recorder)
            .BuildServiceProvider();

    private static async Task RunOnceAsync(BackgroundService job, RecordingRecorder recorder)
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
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
                // Los tokens M2M van con el tenant de plataforma: TenantStatusGateMiddleware los deja pasar.
                new Claim("tenant_id", (actorType == "Service" ? PlatformTenant.Id : Guid.NewGuid()).ToString()),
                new Claim("sub", Guid.NewGuid().ToString()),
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class ScriptedJob(ServiceProvider services, IDistributedLockFactory lockFactory, Func<Task> work)
        : PeriodicPaymentClientJob(
            services.GetRequiredService<IServiceScopeFactory>(),
            lockFactory,
            NullLogger.Instance,
            TimeSpan.FromHours(1),
            TimeSpan.FromMinutes(1)
        )
    {
        public const string Name = "scripted-job";

        protected override string JobName => Name;

        protected override Task RunOnceAsync(IServiceProvider services, CancellationToken ct) => work();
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

    private sealed class AlwaysAcquiredLock : IDistributedLockFactory
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult<IAsyncDisposable?>(new Released());

        private sealed class Released : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class NeverAcquiredLock : IDistributedLockFactory
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult<IAsyncDisposable?>(null);
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}
