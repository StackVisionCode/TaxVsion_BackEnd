using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Calendar.Application.PublicBookings;
using TaxVision.Calendar.Application.PublicBookings.Abstractions;
using TaxVision.Calendar.Infrastructure.Persistence;

namespace TaxVision.Calendar.Infrastructure.Jobs;

/// <summary>
/// Cancela la demo «para reprogramar» cuyo plazo venció sin que el visitante eligiera otra hora (DV2-07). Una
/// reserva por unidad: el cambio y su aviso se guardan juntos; si dos réplicas la toman, la segunda choca con el
/// <c>RowVersion</c> y no publica nada.
/// </summary>
internal sealed class PublicBookingRescheduleDeadlineJob(
    IServiceScopeFactory scopeFactory,
    ILogger<PublicBookingRescheduleDeadlineJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "calendar-public-booking-reschedule-deadline";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private const int BatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopeFactory
            .CreateScope()
            .ServiceProvider.GetRequiredService<IHostApplicationLifetime>()
            .WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    ct => RunAsync(DateTime.UtcNow, ct),
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "PublicBookingRescheduleDeadlineJob failed; retrying on the next tick.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Una pasada: lee las referencias y procesa cada una en su unidad (BB-3).</summary>
    internal async Task<JobBatchSummary> RunAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<PublicBookingRef> targets;
        using (var scope = scopeFactory.CreateScope())
        {
            var bookings = scope.ServiceProvider.GetRequiredService<IPublicBookingRepository>();
            targets = await bookings.ListRescheduleDeadlinePassedAsync(nowUtc, BatchSize, ct);
        }
        if (targets.Count == 0)
            return new JobBatchSummary(0, 0, 0, 0);

        // El job es el origen de la traza: un id por pasada.
        var correlationId = Guid.NewGuid().ToString("N");
        var summary = await TransactionalJobUnit.RunEachAsync<PublicBookingRef, CalendarDbContext>(
            scopeFactory,
            targets,
            async (target, unit, token) =>
            {
                using var trace = unit.Services.GetRequiredService<ICorrelationContext>().Push(correlationId);
                var cancelled = await PublicBookingMaintenance.CancelUnrescheduledAsync(
                    target,
                    unit.Services.GetRequiredService<IPublicBookingRepository>(),
                    unit.Services.GetRequiredService<IBookingPageRepository>(),
                    unit.Services.GetRequiredService<PublicBookingNotices>(),
                    nowUtc,
                    token
                );
                if (cancelled is null)
                    return false;
                // Se guarda primero: si el guardado choca, el aviso nunca sale.
                await unit.DbContext.SaveChangesAsync(token);
                await unit.PublishAsync(cancelled);
                return true;
            },
            logger,
            ct
        );
        if (summary.Committed > 0)
            logger.LogInformation(
                "PublicBookingRescheduleDeadlineJob cancelled {Count} demo(s) with no new time.",
                summary.Committed
            );
        return summary;
    }
}
