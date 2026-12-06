using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// SEC-04: cierra la cuenta de emergencia al vencer (aunque no quede ningún Owner) y avisa una sola vez si nadie la
/// revisó en 24 h. Una cuenta por transacción con outbox; seguro con varias réplicas: quien llega tarde no encuentra
/// nada que cambiar o choca por concurrencia y lo reintenta el próximo barrido.
/// </summary>
public sealed class BreakGlassExpiryService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    IOptions<PlatformAuditOptions> auditOptions,
    ILogger<BreakGlassExpiryService> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "break-glass-expiry";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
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
                logger.LogError(ex, "Emergency access expiry sweep failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        IReadOnlyList<Guid> expired;
        IReadOnlyList<Guid> overdue;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IBreakGlassAccounts>();
            expired = await accounts.GetExpiredActiveAsync(nowUtc, BatchSize, ct);
            overdue = await accounts.GetReviewOverdueAsync(nowUtc, BatchSize, ct);
        }
        if (expired.Count == 0 && overdue.Count == 0)
            return;

        var correlationId = Guid.NewGuid().ToString("N");
        var audit = auditOptions.Value;
        var closed = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            expired,
            (accountId, unit, token) =>
            {
                var services = PlatformScope(unit);
                return BreakGlassSweep.ExpireAsync(
                    accountId,
                    nowUtc,
                    services.GetRequiredService<IUserRepository>(),
                    services.GetRequiredService<IBreakGlassAccounts>(),
                    services.GetRequiredService<SessionAccessCutoff>(),
                    services.GetRequiredService<ICredentialTokenRepository>(),
                    services.GetRequiredService<IAuthAuditWriter>(),
                    audit,
                    unit.Outbox,
                    correlationId,
                    token
                );
            },
            logger,
            ct
        );
        var notified = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            overdue,
            (accountId, unit, token) =>
            {
                var services = PlatformScope(unit);
                return BreakGlassSweep.NotifyReviewOverdueAsync(
                    accountId,
                    nowUtc,
                    services.GetRequiredService<IUserRepository>(),
                    services.GetRequiredService<IBreakGlassAccounts>(),
                    audit,
                    unit.Outbox,
                    correlationId,
                    token
                );
            },
            logger,
            ct
        );

        logger.LogWarning(
            "Emergency access sweep: {Expired} account(s) expired, {Overdue} overdue review notice(s) sent.",
            closed.Committed,
            notified.Committed
        );
    }

    // Todo ocurre en el tenant de plataforma.
    private static IServiceProvider PlatformScope(JobUnitContext<AuthDbContext> unit)
    {
        unit.Services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
        return unit.Services;
    }
}
