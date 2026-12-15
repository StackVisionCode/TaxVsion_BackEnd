using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Jobs;

/// <summary>
/// Pedidos de exportación sin respuesta: cada hora mira cuáles cumplieron los días de la política y vuelve a avisar a
/// los operadores. Nunca libera solo. Un pedido por transacción con outbox; con varias réplicas, la que llega tarde
/// choca por concurrencia y no repite el aviso.
/// </summary>
public sealed class OfficeExportReminderService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<OfficeExportReminderService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas.</summary>
    public const string JobName = "office-export-reminder";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // El outbox de Wolverine necesita la app arrancada.
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    ct => RunOnceAsync(DateTime.UtcNow, ct),
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Office export reminder sweep failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var exports = scope.ServiceProvider.GetRequiredService<IOfficeExportRepository>();
            var policy = await exports.GetPolicyAsync(ct) ?? OfficeExportPolicy.CreateDefault(nowUtc);
            due = await exports.GetDueReminderIdsAsync(nowUtc.AddDays(-policy.ReminderDays), BatchSize, ct);
        }
        if (due.Count == 0)
            return;

        var correlationId = Guid.NewGuid().ToString("N");
        var reminded = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            due,
            (requestId, unit, token) =>
            {
                // Los pedidos son filas de la plataforma.
                unit.Services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
                return OfficeExportReminderSweep.RemindAsync(
                    requestId,
                    nowUtc,
                    unit.Services.GetRequiredService<IOfficeExportRepository>(),
                    unit.Services.GetRequiredService<ITenantRegistry>(),
                    unit.Services.GetRequiredService<IUnitOfWork>(),
                    unit.Outbox,
                    correlationId,
                    token
                );
            },
            logger,
            ct
        );

        logger.LogInformation("Office export reminders: {Count} request(s) still waiting.", reminded.Committed);
    }
}
