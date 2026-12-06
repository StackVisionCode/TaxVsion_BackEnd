using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Ops;

public sealed class JobRunRecorderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Records_last_run()
    {
        var (recorder, store, clock) = Create();
        clock.Now = Start.AddMilliseconds(1500);

        await recorder.RecordAsync("retention", Start, JobRunOutcome.Succeeded, null);

        var run = Assert.Single(store.Saved);
        Assert.Equal("reminder", run.Snapshot.Service);
        Assert.Equal("retention", run.Snapshot.Job);
        Assert.Equal(Start, run.Snapshot.LastStartedAtUtc);
        Assert.Equal(1500, run.Snapshot.DurationMs);
        Assert.Equal(JobRunOutcome.Succeeded, run.Snapshot.Outcome);
        Assert.Null(run.Snapshot.ErrorCode);
        Assert.Equal(0, run.Snapshot.ConsecutiveFailures);
        Assert.Equal(clock.Now, run.Snapshot.LastSucceededAtUtc);
        Assert.Equal(TimeSpan.FromDays(30), run.TimeToLive);
    }

    [Fact]
    public async Task Counts_consecutive_failures_and_a_success_resets_them()
    {
        var (recorder, store, _) = Create();

        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Succeeded, null);
        var lastSuccess = store.Current("sweep")!.LastSucceededAtUtc;
        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Failed, "System.TimeoutException");
        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Failed, "System.TimeoutException");
        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Failed, "System.TimeoutException");

        var failing = store.Current("sweep")!;
        Assert.Equal(3, failing.ConsecutiveFailures);
        Assert.Equal("System.TimeoutException", failing.ErrorCode);
        Assert.Equal(lastSuccess, failing.LastSucceededAtUtc);

        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Succeeded, null);
        Assert.Equal(0, store.Current("sweep")!.ConsecutiveFailures);
    }

    [Fact]
    public async Task A_store_failure_does_not_reach_the_job()
    {
        var store = new InMemoryJobRunStore { Fail = true };
        var recorder = new JobRunRecorder("reminder", store, new ManualClock(), NullLogger<JobRunRecorder>.Instance);

        await recorder.RecordAsync("sweep", Start, JobRunOutcome.Succeeded, null);

        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task A_failed_run_records_only_the_exception_type_and_rethrows()
    {
        var (recorder, store, clock) = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            recorder.RunRecordedAsync(
                "sweep",
                clock,
                _ => throw new InvalidOperationException("customer jane@example.com"),
                CancellationToken.None
            )
        );

        var run = store.Current("sweep")!;
        Assert.Equal(JobRunOutcome.Failed, run.Outcome);
        Assert.Equal("System.InvalidOperationException", run.ErrorCode);
    }

    [Fact]
    public async Task A_cancelled_run_is_not_recorded()
    {
        var (recorder, store, clock) = Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            recorder.RunRecordedAsync("sweep", clock, token => Task.FromCanceled(token), cts.Token)
        );

        Assert.Empty(store.Saved);
    }

    private static (JobRunRecorder Recorder, InMemoryJobRunStore Store, ManualClock Clock) Create()
    {
        var store = new InMemoryJobRunStore();
        var clock = new ManualClock { Now = Start };
        return (new JobRunRecorder("reminder", store, clock, NullLogger<JobRunRecorder>.Instance), store, clock);
    }

    internal sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class InMemoryJobRunStore : IJobRunStore
    {
        public bool Fail { get; init; }

        public List<(JobRunSnapshot Snapshot, TimeSpan TimeToLive)> Saved { get; } = [];

        public JobRunSnapshot? Current(string job) => Saved.LastOrDefault(s => s.Snapshot.Job == job).Snapshot;

        public Task<JobRunSnapshot?> GetAsync(string service, string job, CancellationToken ct = default) =>
            Fail ? throw new InvalidOperationException("redis down") : Task.FromResult(Current(job));

        public Task SaveAsync(JobRunSnapshot snapshot, TimeSpan timeToLive, CancellationToken ct = default)
        {
            Saved.Add((snapshot, timeToLive));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JobRunSnapshot>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobRunSnapshot>>(Saved.Select(s => s.Snapshot).ToList());
    }
}
