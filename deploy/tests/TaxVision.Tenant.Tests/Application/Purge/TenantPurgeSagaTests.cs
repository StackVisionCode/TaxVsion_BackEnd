using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Tests.Application.Purge;

/// <summary>V2-F5-L10: la saga de purga registra el acuse de cada servicio y reintenta a los que faltan.</summary>
public sealed class TenantPurgeSagaTests
{
    private static readonly DateTime ClosedAt = new(2025, 12, 4, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime RequestedAt = new(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Office = Guid.Parse("3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8");

    private readonly InMemoryPurgeRuns _runs = new();
    private readonly CountingUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task Completes_when_all_participants_ack()
    {
        var run = Start(["Reminder", "Customer"]);

        await AckAsync(run, "Reminder", deleted: 4);
        Assert.Equal(TenantPurgeRunStatus.InProgress, run.Status);

        await AckAsync(run, "Customer", deleted: 120, retained: []);
        await AckAsync(run, "Customer", deleted: 0);
        await AckAsync(run, "Unknown", deleted: 9);
        await AckAsync(Guid.NewGuid(), "Customer", deleted: 1);

        Assert.Equal(TenantPurgeRunStatus.Completed, run.Status);
        Assert.Equal(RequestedAt.AddHours(1), run.CompletedAtUtc);
        Assert.Equal(120, run.Steps.Single(s => s.Service == "Customer").DeletedRecords);
        Assert.Equal(2, _unitOfWork.Saves);
    }

    [Fact]
    public async Task Retries_missing_participants()
    {
        var run = Start(["Reminder", "Customer"]);
        await AckAsync(run, "Reminder", deleted: 4);
        var options = new TenantPurgeOptions
        {
            Enabled = true,
            RetryAfterHours = 24,
            MaxAttempts = 2,
        };

        var early = await TenantPurgeRetries.RetryIfDueAsync(run.Id, RequestedAt.AddHours(23), options, "c", _runs);
        Assert.Null(early);

        var retry = await TenantPurgeRetries.RetryIfDueAsync(run.Id, RequestedAt.AddHours(25), options, "c", _runs);

        Assert.NotNull(retry);
        Assert.Equal(run.Id, retry.PurgeRunId);
        Assert.Equal(Office, retry.PurgedTenantId);
        Assert.Equal(Office, retry.TenantId);
        Assert.Equal(2, retry.Attempt);
        Assert.Equal(ClosedAt, retry.ClosedAtUtc);
        Assert.Equal(["Customer"], run.PendingServices);

        var exhausted = await TenantPurgeRetries.RetryIfDueAsync(run.Id, RequestedAt.AddHours(50), options, "c", _runs);
        Assert.Null(exhausted);
        Assert.Equal(TenantPurgeRunStatus.Stalled, run.Status);

        // Un acuse tardío todavía completa la corrida.
        await AckAsync(run, "Customer", deleted: 3);
        Assert.Equal(TenantPurgeRunStatus.Completed, run.Status);
    }

    [Fact]
    public void A_run_needs_participants()
    {
        var result = TenantPurgeRun.Start(Office, ClosedAt, [], RequestedAt);

        Assert.True(result.IsFailure);
    }

    private TenantPurgeRun Start(IReadOnlyList<string> services)
    {
        var run = TenantPurgeRun.Start(Office, ClosedAt, services, RequestedAt).Value;
        _runs.Runs.Add(run);
        return run;
    }

    private Task AckAsync(TenantPurgeRun run, string service, long deleted, IReadOnlyList<string>? retained = null) =>
        AckAsync(run.Id, service, deleted, retained);

    private Task AckAsync(Guid runId, string service, long deleted, IReadOnlyList<string>? retained = null) =>
        TenantPurgeStepCompletedConsumer.Handle(
            new TenantPurgeStepCompletedIntegrationEvent
            {
                TenantId = Office,
                PurgedTenantId = Office,
                PurgeRunId = runId,
                Service = service,
                CompletedAtUtc = RequestedAt.AddHours(1),
                DeletedRecords = deleted,
                RetainedLegalExceptions = retained ?? [],
            },
            _runs,
            _unitOfWork,
            NullLogger<TenantPurgeRun>.Instance,
            CancellationToken.None
        );

    internal sealed class InMemoryPurgeRuns : ITenantPurgeRunRepository
    {
        public List<TenantPurgeRun> Runs { get; } = [];

        public Task AddAsync(TenantPurgeRun run, CancellationToken ct = default)
        {
            Runs.Add(run);
            return Task.CompletedTask;
        }

        public Task<TenantPurgeRun?> GetByIdAsync(Guid runId, CancellationToken ct = default) =>
            Task.FromResult(Runs.FirstOrDefault(r => r.Id == runId));

        public Task<TenantPurgeRun?> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Runs.FirstOrDefault(r => r.TenantId == tenantId));

        public Task<IReadOnlyList<Guid>> ListRetryDueAsync(
            DateTime lastRequestedBefore,
            Guid? after,
            int take,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                Runs.Where(r =>
                        r.Status == TenantPurgeRunStatus.InProgress
                        && r.LastRequestedAtUtc <= lastRequestedBefore
                        && (after == null || r.Id.CompareTo(after.Value) > 0)
                    )
                    .OrderBy(r => r.Id)
                    .Take(take)
                    .Select(r => r.Id)
                    .ToList()
            );
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
