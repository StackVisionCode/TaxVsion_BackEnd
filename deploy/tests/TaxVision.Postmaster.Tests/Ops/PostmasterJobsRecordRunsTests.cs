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
using TaxVision.Postmaster.Api.Jobs;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Domain.ValueObjects;
using TaxVision.Postmaster.Infrastructure.Feedback;
using TaxVision.Postmaster.Infrastructure.Locking;
using TaxVision.Postmaster.Tests.Architecture;
using TaxVision.Postmaster.Tests.Consumers;
using Wolverine;

namespace TaxVision.Postmaster.Tests.Ops;

/// <summary>
/// V2-F8-L02: los jobs de Postmaster registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class PostmasterJobsRecordRunsTests(PostmasterRoutingHostFactory factory)
    : IClassFixture<PostmasterRoutingHostFactory>
{
    [Fact]
    public async Task Feedback_reconciliation_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        var bus = new FakeMessageBus { OnInvoke = _ => Task.FromResult<object?>(0) };
        var job = FeedbackReconciliation(bus, recorder);

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(DeliveryFeedbackReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Feedback_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        // Bus sin respuesta: la vuelta falla.
        var job = FeedbackReconciliation(new FakeMessageBus(), recorder);

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(NotImplementedException).FullName, run.ErrorCode);
    }

    [Fact]
    public void Every_periodic_job_takes_the_recorder()
    {
        Type[] jobs =
        [
            typeof(DeliveryFeedbackReconciliationJob),
            typeof(IdempotencyCleanupJob),
            typeof(UnmatchedDeliveryFeedbackCleanupJob),
            typeof(DemoProspectSendRetentionJob),
        ];
        var names = new HashSet<string>();
        foreach (var job in jobs)
        {
            Assert.Contains(
                job.GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IJobRunRecorder) && p.IsOptional
            );
            var name = (string?)job.GetField("JobName")?.GetRawConstantValue();
            Assert.StartsWith("postmaster-", name);
            Assert.True(names.Add(name!), $"Repeated job name {name}.");
        }
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("postmaster", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("postmaster", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    // Sin Redis el candado de líder siempre se obtiene; sin la clave de SMTP2GO solo corre la parte del buzón.
    private static DeliveryFeedbackReconciliationJob FeedbackReconciliation(
        FakeMessageBus bus,
        RecordingRecorder recorder
    )
    {
        var provider = new ServiceCollection()
            .AddSingleton<IDeliveryFeedbackCapabilities, NoPullCapabilities>()
            .AddSingleton<IMessageBus>(bus)
            .BuildServiceProvider();
        return new DeliveryFeedbackReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StartedLifetime(),
            new JobLeaderLock(provider),
            Options.Create(new DeliveryFeedbackReconciliationOptions()),
            NullLogger<DeliveryFeedbackReconciliationJob>.Instance,
            recorder
        );
    }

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
                new Claim("tenant_id", Guid.NewGuid().ToString()),
                new Claim("sub", Guid.NewGuid().ToString()),
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class NoPullCapabilities : IDeliveryFeedbackCapabilities
    {
        public bool SupportsPush(FeedbackSource source) => false;

        public bool SupportsPull(FeedbackSource source) => false;

        public IDeliveryFeedbackTranslator? FindTranslator(FeedbackSource source) => null;

        public IDeliveryFeedbackPoller? FindPoller(FeedbackSource source) => null;

        public IEngagementFeedbackPoller? FindEngagementPoller(FeedbackSource source) => null;
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted { get; } = new(canceled: true);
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
