using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.SecurityAlerts;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// SP-37: cada minuto busca inicios fallidos, accesos denegados, roles de administrador o dueño concedidos y acciones
/// de soporte, con los umbrales de la base. Una alerta por transacción con outbox; con varias réplicas, la clave
/// única deja pasar solo una.
/// </summary>
public sealed class SecurityAlertMonitorService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<SecurityAlertMonitorService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "security-alerts";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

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
                logger.LogError(ex, "Security alert sweep failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<SecurityAlertCandidate> candidates;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
            var store = scope.ServiceProvider.GetRequiredService<ISecurityAlertStore>();
            var policy = await store.GetPolicyAsync(ct) ?? SecurityAlertPolicy.CreateDefault(nowUtc);
            candidates = await SecurityAlertSweep.DetectAsync(
                policy,
                scope.ServiceProvider.GetRequiredService<ISecurityAlertSignals>(),
                nowUtc,
                ct
            );
        }
        if (candidates.Count == 0)
            return;

        var correlationId = Guid.NewGuid().ToString("N");
        var raised = await TransactionalJobUnit.RunEachAsync<SecurityAlertCandidate, AuthDbContext>(
            scopeFactory,
            candidates,
            (candidate, unit, token) =>
            {
                unit.Services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
                return SecurityAlertSweep.RaiseAsync(
                    candidate,
                    nowUtc,
                    unit.Services.GetRequiredService<ISecurityAlertStore>(),
                    unit.Outbox,
                    correlationId,
                    token
                );
            },
            logger,
            ct
        );

        if (raised.Committed > 0)
            logger.LogWarning("Security alert sweep raised {Count} alert(s).", raised.Committed);
    }
}
