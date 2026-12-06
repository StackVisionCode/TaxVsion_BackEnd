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
/// V2-F7-L04: devuelve a la página a los anfitriones pausados cuya fecha de regreso llegó. Una página por unidad: el
/// cambio y sus avisos se guardan juntos; si dos réplicas la toman, la segunda choca con el <c>RowVersion</c>.
/// </summary>
internal sealed class BookingPageHostResumeJob(
    IServiceScopeFactory scopeFactory,
    ILogger<BookingPageHostResumeJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "calendar-booking-page-host-resume";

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
                logger.LogError(ex, "BookingPageHostResumeJob failed; retrying on the next tick.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Una pasada: lee las referencias y procesa cada una en su unidad (BB-3).</summary>
    internal async Task<JobBatchSummary> RunAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<BookingPageRef> targets;
        using (var scope = scopeFactory.CreateScope())
        {
            var pages = scope.ServiceProvider.GetRequiredService<IBookingPageRepository>();
            targets = await pages.ListPagesWithDueResumesAsync(nowUtc, BatchSize, ct);
        }
        if (targets.Count == 0)
            return new JobBatchSummary(0, 0, 0, 0);

        // El job es el origen de la traza: un id por pasada.
        var correlationId = Guid.NewGuid().ToString("N");
        var summary = await TransactionalJobUnit.RunEachAsync<BookingPageRef, CalendarDbContext>(
            scopeFactory,
            targets,
            async (target, unit, token) =>
            {
                using var trace = unit.Services.GetRequiredService<ICorrelationContext>().Push(correlationId);
                var page = await BookingPageMaintenance.ResumeDueHostsAsync(
                    target,
                    unit.Services.GetRequiredService<IBookingPageRepository>(),
                    nowUtc,
                    token
                );
                if (page is null)
                    return false;
                // Se guarda primero: si el guardado choca, los avisos nunca salen.
                await unit.DbContext.SaveChangesAsync(token);
                foreach (var resumed in BookingPageMaintenance.DrainHostEvents(page, correlationId))
                    await unit.PublishAsync(resumed);
                return true;
            },
            logger,
            ct
        );
        if (summary.Committed > 0)
            logger.LogInformation("BookingPageHostResumeJob resumed hosts on {Count} page(s).", summary.Committed);
        return summary;
    }
}
