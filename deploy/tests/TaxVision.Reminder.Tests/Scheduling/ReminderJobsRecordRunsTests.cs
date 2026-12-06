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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Reminder.Application.Reminders.Abstractions;
using TaxVision.Reminder.Infrastructure.Scheduling;
using TaxVision.Reminder.Tests.Architecture;
using TaxVision.Reminder.Tests.Reminders;
using Wolverine.Runtime;

namespace TaxVision.Reminder.Tests.Scheduling;

/// <summary>
/// V2-F8-L01 (piloto): los dos barridos de Reminder registran cada vuelta con <see cref="IJobRunRecorder"/>, y el
/// servicio publica <c>internal/ops/messaging</c> (solo token de servicio) y la ruta de la auditoría del operador.
/// </summary>
public sealed class ReminderJobsRecordRunsTests(ReminderRoutingHostFactory factory)
    : IClassFixture<ReminderRoutingHostFactory>
{
    [Fact]
    public async Task Reconciliation_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<IReminderRepository>(new FakeReminderRepository())
            .BuildServiceProvider();
        var job = new ReminderScheduleReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new RecordingScheduler(),
            Options.Create(new ReminderSchedulingOptions()),
            NullLogger<ReminderScheduleReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ReminderScheduleReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection().BuildServiceProvider();
        var job = new ReminderScheduleReconciliationJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new RecordingScheduler(),
            Options.Create(new ReminderSchedulingOptions()),
            NullLogger<ReminderScheduleReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Retention_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var provider = new ServiceCollection().BuildServiceProvider();
        var job = new ReminderRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ReminderSchedulingOptions { RetentionMonths = 0 }),
            NullLogger<ReminderRetentionJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(ReminderRetentionJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("reminder", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("reminder", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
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
            SourceService = "reminder",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task RunOnceAsync(
        Microsoft.Extensions.Hosting.BackgroundService job,
        RecordingRecorder recorder
    )
    {
        await job.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (recorder.Runs.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        await job.StopAsync(CancellationToken.None);
    }

    private sealed class RecordingRecorder : IJobRunRecorder
    {
        public System.Collections.Concurrent.ConcurrentQueue<(
            string Job,
            JobRunOutcome Outcome,
            string? ErrorCode
        )> Runs { get; } = new();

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
