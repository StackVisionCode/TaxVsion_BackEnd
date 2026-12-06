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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Mobile.Infrastructure.Photos;
using TaxVision.Mobile.Infrastructure.RateLimiting;
using TaxVision.Mobile.Infrastructure.Retention;
using TaxVision.Mobile.Infrastructure.Scheduling;
using TaxVision.Mobile.Tests.Architecture;

namespace TaxVision.Mobile.Tests.Ops;

/// <summary>
/// V2-F8-L02: los jobs de Mobile registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class MobileJobsRecordRunsTests(MobileRoutingHostFactory factory)
    : IClassFixture<MobileRoutingHostFactory>
{
    [Fact]
    public async Task Gps_retention_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        // Otra réplica tiene el candado: la vuelta termina sin purgar.
        var job = GpsRetention(new FakeLocks(_ => null), recorder);

        Assert.True(await job.RunOnceSafeAsync(default));

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(MileageGpsRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Gps_retention_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        var job = GpsRetention(new FakeLocks(_ => throw new InvalidOperationException("redis is down")), recorder);

        Assert.False(await job.RunOnceSafeAsync(default));

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public void Every_periodic_job_takes_the_recorder()
    {
        Type[] jobs =
        [
            typeof(VehiclePhotoPendingSweepJob),
            typeof(MileageGpsRetentionJob),
            typeof(TenantEntitlementsReconciliationJob),
        ];
        var names = new HashSet<string>();
        foreach (var job in jobs)
        {
            Assert.Contains(
                job.GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IJobRunRecorder) && p.IsOptional
            );
            var name = (string?)job.GetField("JobName")?.GetRawConstantValue();
            Assert.StartsWith("mobile-", name);
            Assert.True(names.Add(name!), $"Repeated job name {name}.");
        }
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("mobile", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("mobile", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    private static MileageGpsRetentionJob GpsRetention(IDistributedLockFactory locks, RecordingRecorder recorder) =>
        new(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            locks,
            Options.Create(new MileageGpsRetentionOptions()),
            TimeProvider.System,
            NullLogger<MileageGpsRetentionJob>.Instance,
            recorder
        );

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

    private sealed class FakeLocks(Func<string, IAsyncDisposable?> acquire) : IDistributedLockFactory
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            Task.FromResult(acquire(key));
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
