using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Infrastructure.Persistence;

namespace TaxVision.Campaigns.Infrastructure.Jobs;

/// <summary>D-79: opciones del job que borra la prueba de consentimiento vencida (<c>Campaigns:ConsentProofRetention</c>).</summary>
public sealed class MarketingConsentProofRetentionOptions
{
    public const string SectionName = "Campaigns:ConsentProofRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: cuenta por oficina y lo escribe en el log, sin borrar. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Resultado de una vuelta: modo y filas por oficina (contadas en simulación, borradas en real).</summary>
public sealed record MarketingConsentProofRetentionRun(bool DryRun, IReadOnlyDictionary<Guid, int> ByTenant);

/// <summary>
/// D-79: borra la prueba de consentimiento de las oficinas purgadas cuando pasan los años de la política (5 por
/// defecto, editable en la consola). Una oficina por transacción; empieza en simulación.
/// </summary>
public sealed class MarketingConsentProofRetentionJob(
    IServiceProvider services,
    IOptionsMonitor<MarketingConsentProofRetentionOptions> options,
    ILogger<MarketingConsentProofRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas.</summary>
    public const string JobName = "campaign-consent-proof-retention";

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
                    logger.LogError(ex, "Marketing consent proof retention failed; will retry next interval.");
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

    public async Task<MarketingConsentProofRetentionRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var byTenant = new Dictionary<Guid, int>();
        DateTime cutoff;
        List<(Guid TenantId, int Count)> expired;
        using (var scope = services.CreateScope())
        {
            var rules = await scope
                .ServiceProvider.GetRequiredService<IMarketingConsentPolicyRepository>()
                .GetRulesAsync(ct);
            cutoff = Clock.GetUtcNow().UtcDateTime.AddYears(-rules.PurgedProofRetentionYears);
            expired =
            [
                .. (
                    await Expired(scope.ServiceProvider.GetRequiredService<CampaignsDbContext>(), cutoff)
                        .GroupBy(c => c.TenantId)
                        .Select(g => new { g.Key, Count = g.Count() })
                        .ToListAsync(ct)
                ).Select(g => (g.Key, g.Count)),
            ];
        }

        foreach (var (tenantId, count) in expired)
        {
            if (dryRun)
            {
                byTenant[tenantId] = count;
                logger.LogInformation(
                    "Consent proof retention dry run: would delete {Count} consent proofs of purged tenant {TenantId} older than {Cutoff}.",
                    count,
                    tenantId,
                    cutoff
                );
                continue;
            }

            // Una oficina por transacción: un fallo no deja a medias a la siguiente.
            try
            {
                using var scope = services.CreateScope();
                var deleted = await Expired(scope.ServiceProvider.GetRequiredService<CampaignsDbContext>(), cutoff)
                    .Where(c => c.TenantId == tenantId)
                    .ExecuteDeleteAsync(ct);
                if (deleted > 0)
                    byTenant[tenantId] = deleted;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Consent proof retention failed for tenant {TenantId}.", tenantId);
            }
        }

        if (byTenant.Count > 0)
            logger.LogInformation(
                "Consent proof retention {Mode}: {Rows} proofs of {Tenants} purged tenants.",
                dryRun ? "dry run" : "deleted",
                byTenant.Values.Sum(),
                byTenant.Count
            );
        return new MarketingConsentProofRetentionRun(dryRun, byTenant);
    }

    // Solo filas de oficinas purgadas cuyo plazo ya venció.
    private static IQueryable<Domain.Consent.MarketingConsent> Expired(CampaignsDbContext db, DateTime cutoff) =>
        db
            .MarketingConsents.IgnoreQueryFilters()
            .Where(c => c.TenantPurgedAtUtc != null && c.TenantPurgedAtUtc < cutoff);
}
