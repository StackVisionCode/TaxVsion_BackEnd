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
using TaxVision.Notes.Infrastructure.Jobs;
using TaxVision.Notes.Tests.Architecture;

namespace TaxVision.Notes.Tests.Ops;

/// <summary>
/// V2-F8-L02: los jobs de Notes registran cada vuelta con <see cref="IJobRunRecorder"/> y el servicio publica
/// <c>internal/ops/messaging</c> solo con token de servicio.
/// </summary>
public sealed class NotesJobsRecordRunsTests(NotesRoutingHostFactory factory) : IClassFixture<NotesRoutingHostFactory>
{
    [Fact]
    public async Task Directory_reconciliation_records_a_successful_run()
    {
        var recorder = new RecordingRecorder();
        var services = new ServiceCollection();
        services.AddSingleton<IHostApplicationLifetime, StartedLifetime>();
        services.AddSingleton(Options.Create(new CustomerDirectoryReconciliationOptions { Enabled = false }));
        var job = new CustomerDirectoryReconciliationJob(
            services.BuildServiceProvider(),
            NullLogger<CustomerDirectoryReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(CustomerDirectoryReconciliationJob.JobName, run.Job);
        Assert.Equal(JobRunOutcome.Succeeded, run.Outcome);
    }

    [Fact]
    public async Task Directory_reconciliation_records_a_failed_run_with_the_exception_type()
    {
        var recorder = new RecordingRecorder();
        // Sin opciones registradas la vuelta falla.
        var services = new ServiceCollection();
        services.AddSingleton<IHostApplicationLifetime, StartedLifetime>();
        var job = new CustomerDirectoryReconciliationJob(
            services.BuildServiceProvider(),
            NullLogger<CustomerDirectoryReconciliationJob>.Instance,
            recorder
        );

        await RunOnceAsync(job, recorder);

        var run = Assert.Single(recorder.Runs);
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal(typeof(InvalidOperationException).FullName, run.ErrorCode);
    }

    [Fact]
    public void Every_periodic_job_takes_the_recorder()
    {
        Type[] jobs =
        [
            typeof(CustomerDirectoryReconciliationJob),
            typeof(PendingAttachmentReconciliationJob),
            typeof(TenantCustomerFullReconciliationJob),
        ];
        var names = new HashSet<string>();
        foreach (var job in jobs)
        {
            Assert.Contains(
                job.GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IJobRunRecorder) && p.IsOptional
            );
            var name = (string?)job.GetField("JobName")?.GetRawConstantValue();
            Assert.StartsWith("notes-", name);
            Assert.True(names.Add(name!), $"Repeated job name {name}.");
        }
    }

    [Fact]
    public async Task The_service_turns_platform_ops_on()
    {
        var recorder = factory.Services.GetRequiredService<IJobRunRecorder>();
        Assert.Equal("notes", Assert.IsType<JobRunRecorder>(recorder).ServiceName);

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
        Assert.Equal("notes", (await status.Content.ReadFromJsonAsync<MessagingStatusResponse>())!.Service);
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
