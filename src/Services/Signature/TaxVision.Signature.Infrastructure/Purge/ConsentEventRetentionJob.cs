using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Domain.Consents;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Purge;

/// <summary>CP-19 (D-41): opciones del job que quita IP y navegador de los consentimientos (<c>Signature:ConsentRetention</c>).</summary>
public sealed class ConsentEventRetentionOptions
{
    public const string SectionName = "Signature:ConsentRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: cuenta por oficina y lo escribe en el log, sin cambiar nada. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Años tras el fin de la cuenta (la purga de la oficina).</summary>
    public int RetentionYears { get; set; } = 7;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Resultado de una vuelta: modo y filas por oficina (contadas en simulación, reducidas en real).</summary>
public sealed record ConsentEventRetentionRun(bool DryRun, IReadOnlyDictionary<Guid, int> ByTenant);

/// <summary>
/// CP-19 (D-41): el consentimiento de firma sobrevive a la purga como prueba (versión, texto, hash y fecha). Pasado el
/// plazo, se quitan la IP y el navegador. Una oficina por transacción; empieza en simulación.
/// </summary>
public sealed class ConsentEventRetentionJob(
    IServiceScopeFactory scopes,
    IOptionsMonitor<ConsentEventRetentionOptions> options,
    ILogger<ConsentEventRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "signature-consent-retention";

    private TimeProvider Clock => clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var current = options.CurrentValue;
            if (current.Enabled)
            {
                try
                {
                    await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                        JobName,
                        Clock,
                        token => RunAsync(current.DryRun, token),
                        stoppingToken
                    );
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Signature consent retention failed; will retry next interval.");
                }
            }

            try
            {
                await Task.Delay(current.Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<ConsentEventRetentionRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var cutoff = Clock.GetUtcNow().UtcDateTime.AddYears(-Math.Max(1, options.CurrentValue.RetentionYears));
        List<(Guid TenantId, int Count)> expired;
        using (var scope = scopes.CreateScope())
            expired =
            [
                .. (
                    await Expired(scope.ServiceProvider.GetRequiredService<SignatureDbContext>(), cutoff)
                        .GroupBy(c => c.TenantId)
                        .Select(g => new { g.Key, Count = g.Count() })
                        .ToListAsync(ct)
                ).Select(g => (g.Key, g.Count)),
            ];

        var byTenant = new Dictionary<Guid, int>();
        foreach (var (tenantId, count) in expired)
        {
            if (dryRun)
            {
                byTenant[tenantId] = count;
                logger.LogInformation(
                    "Signature consent retention dry run: would drop IP and browser from {Count} consents of purged tenant {TenantId}.",
                    count,
                    tenantId
                );
                continue;
            }

            // Una oficina por transacción: un fallo no deja a medias a la siguiente.
            try
            {
                using var scope = scopes.CreateScope();
                var reduced = await Expired(scope.ServiceProvider.GetRequiredService<SignatureDbContext>(), cutoff)
                    .Where(c => c.TenantId == tenantId)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(c => c.ClientIp, (string?)null).SetProperty(c => c.UserAgent, (string?)null),
                        ct
                    );
                if (reduced > 0)
                    byTenant[tenantId] = reduced;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Signature consent retention failed for tenant {TenantId}.", tenantId);
            }
        }

        if (byTenant.Count > 0)
            logger.LogInformation(
                "Signature consent retention {Mode}: {Rows} consents of {Tenants} purged tenants.",
                dryRun ? "dry run" : "reduced",
                byTenant.Values.Sum(),
                byTenant.Count
            );
        return new ConsentEventRetentionRun(dryRun, byTenant);
    }

    // Solo consentimientos de oficinas purgadas, vencidos y que aún guardan IP o navegador.
    private static IQueryable<ConsentEvent> Expired(SignatureDbContext db, DateTime cutoff) =>
        db
            .ConsentEvents.IgnoreQueryFilters()
            .Where(c =>
                c.TenantPurgedAtUtc != null
                && c.TenantPurgedAtUtc < cutoff
                && (c.ClientIp != null || c.UserAgent != null)
            );
}
