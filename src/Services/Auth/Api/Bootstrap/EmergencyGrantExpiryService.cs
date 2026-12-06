using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.EmergencyGrants;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// DV2-05: vence cada minuto las concesiones de emergencia activas pasada su hora y las solicitudes sin aprobar fuera
/// de plazo. Una concesión por transacción con outbox; con varias réplicas, quien llega tarde no encuentra nada que
/// cambiar o choca por concurrencia y lo reintenta el próximo barrido.
/// </summary>
public sealed class EmergencyGrantExpiryService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    IOptions<PlatformAuditOptions> auditOptions,
    ILogger<EmergencyGrantExpiryService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "emergency-grant-expiry";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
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
                logger.LogError(ex, "Emergency grant expiry sweep failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        await using (var scope = scopeFactory.CreateAsyncScope())
            due = await scope
                .ServiceProvider.GetRequiredService<IEmergencyAccessGrantRepository>()
                .GetDueAsync(nowUtc, BatchSize, ct);
        if (due.Count == 0)
            return;

        var correlationId = Guid.NewGuid().ToString("N");
        var audit = auditOptions.Value;
        var expired = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            due,
            (grantId, unit, token) =>
            {
                // Todo ocurre en el tenant de plataforma.
                unit.Services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
                var services = unit.Services;
                return EmergencyGrantSweep.ExpireAsync(
                    grantId,
                    nowUtc,
                    services.GetRequiredService<IEmergencyAccessGrantRepository>(),
                    services.GetRequiredService<IUserRepository>(),
                    services.GetRequiredService<IRoleRepository>(),
                    services.GetRequiredService<IPlatformOwners>(),
                    audit,
                    services.GetRequiredService<BuildingBlocks.Persistence.IUnitOfWork>(),
                    unit.Outbox,
                    correlationId,
                    token
                );
            },
            logger,
            ct
        );

        logger.LogWarning("Emergency grant sweep: {Expired} grant(s) expired.", expired.Committed);
    }
}
