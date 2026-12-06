using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Tasks.Application.Counters.Abstractions;
using TaxVision.Tasks.Application.Tasks.Abstractions;
using TaxVision.Tasks.Infrastructure.Jobs;
using TaxVision.Tasks.Tests.Architecture;
using TaxVision.Tasks.Tests.ClientForms;

namespace TaxVision.Tasks.Tests.Jobs;

/// <summary>
/// V2-F8-L02: los jobs periódicos de Tasks registran cada vuelta con <see cref="IJobRunRecorder"/>, y el servicio
/// publica <c>internal/ops/messaging</c> solo para tokens de servicio.
/// </summary>
public sealed class TasksJobsRecordRunsTests(TasksRoutingHostFactory factory) : IClassFixture<TasksRoutingHostFactory>
{
    // De una sola vez al arrancar o solo refrescan métricas: no son barridos con corrida propia.
    private static readonly string[] NotPeriodic =
    [
        "ClientFormNotificationSettingsBackfillJob",
        "LibrarySeeder",
        "FormReEncryptionJob",
        "ClientFormsBacklogJob",
        "ClientFormsKeyVersionJob",
    ];

    [Fact]
    public async Task Trash_purge_records_each_run()
    {
        var recorder = new RecordingRecorder();
        using var services = new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime, StartedLifetime>()
            .AddScoped<ITaskTrashReader, EmptyTrash>()
            .BuildServiceProvider();

        await RunOnceAsync(TrashJob(services, recorder), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(TaskTrashPurgeJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Trash_purge_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        using var services = new ServiceCollection()
            .AddSingleton<IHostApplicationLifetime, StartedLifetime>()
            .BuildServiceProvider();

        await RunOnceAsync(TrashJob(services, recorder), recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public async Task Counter_reconciliation_records_a_failed_run()
    {
        var recorder = new RecordingRecorder();
        using var services = new ServiceCollection()
            .AddSingleton<ICounterReconciler, BrokenReconciler>()
            .AddSingleton<ITaskMetrics, RecordingTaskMetrics>()
            .AddSingleton<ICorrelationContext, TestCorrelationContext>()
            .BuildServiceProvider();
        var job = new CounterReconciliationJob(services, NullLogger<CounterReconciliationJob>.Instance, recorder);

        await job.RunOnceSafeAsync(CancellationToken.None);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(CounterReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(TimeoutException).FullName, run.ErrorCode);
    }

    [Fact]
    public void Every_periodic_job_declares_its_name_and_takes_the_recorder()
    {
        var jobs = typeof(TaskTrashPurgeJob)
            .Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(BackgroundService).IsAssignableFrom(t))
            .Where(t => !NotPeriodic.Contains(t.Name))
            .ToList();
        Assert.Equal(11, jobs.Count);

        var names = new List<string>();
        foreach (var job in jobs)
        {
            var field = job.GetField("JobName", BindingFlags.Public | BindingFlags.Static);
            Assert.True(field is { IsLiteral: true }, $"{job.Name} has no JobName constant.");
            names.Add((string)field!.GetRawConstantValue()!);
            Assert.True(
                job.GetConstructors()
                    .Single()
                    .GetParameters()
                    .Any(p => p.ParameterType == typeof(IJobRunRecorder) && p.HasDefaultValue),
                $"{job.Name} does not take an optional IJobRunRecorder."
            );
        }
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("tasks", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("tasks", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
    }

    private static TaskTrashPurgeJob TrashJob(ServiceProvider services, RecordingRecorder recorder) =>
        new(services, NullLogger<TaskTrashPurgeJob>.Instance, recorder);

    private sealed class EmptyTrash : ITaskTrashReader
    {
        public Task<TaskTrashPage> ListAsync(
            Guid tenantId,
            Guid? visibleTo,
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new TaskTrashPage([], 0));

        public Task<IReadOnlyList<(Guid TenantId, Guid RootId)>> ListExpiredRootsAsync(
            DateTime deletedBeforeUtc,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<(Guid TenantId, Guid RootId)>>([]);
    }

    private sealed class BrokenReconciler : ICounterReconciler
    {
        public Task<int> ReconcileAsync(int take, CancellationToken ct = default) =>
            throw new TimeoutException("database unreachable");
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
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}
