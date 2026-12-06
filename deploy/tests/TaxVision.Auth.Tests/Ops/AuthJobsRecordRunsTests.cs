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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Api.Jobs;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Tests.Application;
using TaxVision.Auth.Tests.Architecture;

namespace TaxVision.Auth.Tests.Ops;

/// <summary>
/// V2-F8-L02: los barridos periódicos de Auth registran cada vuelta con <see cref="IJobRunRecorder"/>, y Auth publica
/// <c>internal/ops/messaging</c> (solo token de servicio).
/// </summary>
public sealed class AuthJobsRecordRunsTests(AuthRoutingHostFactory factory) : IClassFixture<AuthRoutingHostFactory>
{
    // Jobs periódicos de Auth; los de arranque de una sola vez no registran corridas.
    public static readonly Type[] PeriodicJobs =
    [
        typeof(AuthMaintenanceService),
        typeof(BreakGlassExpiryService),
        typeof(EmergencyGrantExpiryService),
        typeof(ExpiredPermissionDeniesService),
        typeof(OffboardingRunsSweepJob),
        typeof(OnboardingExpirationJob),
        typeof(OnboardingOrphanDetectorJob),
        typeof(OnboardingRegistrationReminderScheduler),
        typeof(OnboardingRetryScheduler),
        typeof(PermissionsReconciliationService),
        typeof(TenantDomainProvisioningPoller),
    ];

    [Fact]
    public void Every_periodic_job_has_its_own_run_name()
    {
        var names = PeriodicJobs.Select(type => type.GetField("JobName")?.GetRawConstantValue() as string).ToList();

        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Emergency_grant_expiry_records_each_run()
    {
        var recorder = new RecordingRecorder();
        var job = EmergencyGrantJob(
            new ServiceCollection().AddSingleton<IEmergencyAccessGrantRepository>(
                new InMemoryEmergencyAccessGrantRepository()
            ),
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(EmergencyGrantExpiryService.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Emergency_grant_expiry_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        // Sin repositorio registrado, la vuelta falla.
        var job = EmergencyGrantJob(new ServiceCollection(), recorder);

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(EmergencyGrantExpiryService.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Onboarding_retry_records_a_failed_run()
    {
        var recorder = new RecordingRecorder();
        var job = new OnboardingRetryScheduler(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new StartedLifetime(),
            NullLogger<OnboardingRetryScheduler>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(OnboardingRetryScheduler.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    private static EmergencyGrantExpiryService EmergencyGrantJob(
        IServiceCollection services,
        IJobRunRecorder recorder
    ) =>
        new(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new StartedLifetime(),
            Options.Create(new PlatformAuditOptions()),
            NullLogger<EmergencyGrantExpiryService>.Instance,
            recorder
        );

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("auth", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("auth", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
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
