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
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Domain.Reservations;
using TaxVision.Growth.Infrastructure.Persistence;
using TaxVision.Growth.Infrastructure.Scheduling;
using TaxVision.Growth.Tests.Architecture;

namespace TaxVision.Growth.Tests.Infrastructure;

/// <summary>
/// V2-F8-L02: los barridos de Growth registran cada vuelta con <see cref="IJobRunRecorder"/>, y el servicio publica
/// <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class GrowthJobsRecordRunsTests(GrowthRoutingHostFactory factory)
    : IClassFixture<GrowthRoutingHostFactory>
{
    // Program siembra el programa de referidos al arrancar: base en memoria para no tocar SQL.
    private readonly WebApplicationFactory<Program> _host = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<GrowthDbContext>>();
            services.RemoveAll<DbContextOptions<GrowthDbContext>>();
            services.AddDbContext<GrowthDbContext>(options => options.UseInMemoryDatabase("growth-platform-ops"));
        })
    );

    [Fact]
    public async Task Reservation_expiry_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<ICodeReservationRepository>(new NoReservations())
            .BuildServiceProvider();
        var job = new ReservationExpirySweeper(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ReservationExpirySweeper>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ReservationExpirySweeper.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Reservation_expiry_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection().BuildServiceProvider();
        var job = new ReservationExpirySweeper(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ReservationExpirySweeper>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Code_expiry_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection().BuildServiceProvider();
        var job = new CodeDefinitionExpirySweeper(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CodeDefinitionExpirySweeper>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(CodeDefinitionExpirySweeper.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task Referral_reward_grants_record_each_round()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection().BuildServiceProvider();
        var job = new ReferralRewardGrantWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ReferralRewardGrantWorker>.Instance,
            recorder,
            new FastClock()
        );

        await RunOnceAsync(job, recorder);

        var run = recorder.Runs.First();
        Assert.Equal(ReferralRewardGrantWorker.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = _host.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("growth", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        using var host = _host.WithWebHostBuilder(b => b.UseSetting("Jwt:Secret", secret));
        var client = host.CreateClient();

        var anonymous = await client.GetAsync("/internal/ops/messaging");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var asOffice = Get(Token(secret, "TenantAdmin"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(asOffice)).StatusCode);

        using var asService = Get(Token(secret, "Service"));
        var status = await client.SendAsync(asService);
        Assert.True(status.IsSuccessStatusCode, $"{status.StatusCode}: {await status.Content.ReadAsStringAsync()}");
        Assert.Equal("growth", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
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

    private sealed class NoReservations : ICodeReservationRepository
    {
        public Task<CodeReservation?> GetByIdAsync(Guid tenantId, Guid reservationId, CancellationToken ct = default) =>
            Task.FromResult<CodeReservation?>(null);

        public Task AddAsync(CodeReservation reservation, CancellationToken ct = default) => Task.CompletedTask;

        public Task<IReadOnlyList<ExpiredReservationRef>> GetActiveExpiredAsync(
            DateTime nowUtc,
            int batchSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<ExpiredReservationRef>>([]);
    }

    // La espera de arranque del worker dura milisegundos en vez de 20 s.
    private sealed class FastClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, Shrink(dueTime), Shrink(period));

        private static TimeSpan Shrink(TimeSpan value) =>
            value == Timeout.InfiniteTimeSpan ? value : TimeSpan.FromMilliseconds(10);
    }
}
