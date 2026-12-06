using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Infrastructure.Compliance;
using TaxVision.Tenant.Infrastructure.Retention;
using TaxVision.Tenant.Infrastructure.Scheduling;
using TaxVision.Tenant.Infrastructure.Team;
using TaxVision.Tenant.Tests.Architecture;

namespace TaxVision.Tenant.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: los jobs de Tenant registran cada vuelta con <see cref="IJobRunRecorder"/>, y el servicio publica
/// <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class TenantJobsRecordRunsTests(TenantRoutingHostFactory factory)
    : IClassFixture<TenantRoutingHostFactory>
{
    [Fact]
    public async Task Wisp_review_reminders_record_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider();
        var job = new WispReviewReminderJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedLock(null),
            Options.Create(new WispReviewReminderOptions()),
            NullLogger<WispReviewReminderJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(WispReviewReminderJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Wisp_review_reminders_record_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider();
        var job = new WispReviewReminderJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedLock(new InvalidOperationException("redis down")),
            Options.Create(new WispReviewReminderOptions()),
            NullLogger<WispReviewReminderJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Tenant_retention_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider();
        var job = new TenantRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedLock(new InvalidOperationException("redis down")),
            Options.Create(new TenantRetentionOptions()),
            Options.Create(new TenantPurgeOptions { Enabled = true }),
            NullLogger<TenantRetentionJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(TenantRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Activity_retention_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = Provider();
        var job = new ActivityRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedLock(null),
            Options.Create(new ActivityRetentionOptions()),
            NullLogger<ActivityRetentionJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ActivityRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("tenant", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("tenant", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    private static ServiceProvider Provider() =>
        new ServiceCollection().AddSingleton<IHostApplicationLifetime>(new StartedLifetime()).BuildServiceProvider();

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

    // Sin lock (otra réplica lo tiene) la vuelta sale bien sin trabajo; con excepción, falla.
    private sealed class FixedLock(Exception? failure) : IDistributedLockFactory
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            failure is null ? Task.FromResult<IAsyncDisposable?>(null) : Task.FromException<IAsyncDisposable?>(failure);
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}
