using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Metrics;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>Bandera e intervalo de la foto mensual del MRR.</summary>
public sealed class MrrSnapshotOptions
{
    public const string SectionName = "Subscription:MrrSnapshot";

    public bool Enabled { get; set; } = true;
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);
    public TimeSpan LockTtl { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// V2-F6-L09: guarda la foto del MRR del mes que acaba de cerrar. Una unidad (TransactionalJobUnit) por mes;
/// si la foto ya existe no hace nada, así que repetir el tick o tener dos réplicas no duplica. No publica eventos.
/// </summary>
public sealed class MrrSnapshotJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<MrrSnapshotJob> logger,
    IOptions<MrrSnapshotOptions> options,
    TimeProvider clock
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, options.Value.Interval, options.Value.LockTtl)
{
    protected override string JobName => "mrr-monthly-snapshot";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        if (!options.Value.Enabled)
            return;

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var month = MrrSnapshotStep.ClosedMonthOf(nowUtc);
        var result = await RunUnitAsync(
            (unit, token) =>
                MrrSnapshotStep.TakeAsync(
                    month,
                    unit.Services.GetRequiredService<ICommercialMetricsReader>(),
                    unit.Services.GetRequiredService<IMrrSnapshotRepository>(),
                    nowUtc,
                    token
                ),
            ct
        );

        if (result.Outcome == BuildingBlocks.Jobs.JobUnitOutcome.Committed)
            Logger.LogInformation("MrrSnapshotJob saved the MRR snapshot of {Month:yyyy-MM}.", month);
    }
}
