using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Tasks.ClientForms.Domain.Consents;
using TaxVision.Tasks.Infrastructure.Persistence;

namespace TaxVision.Tasks.Infrastructure.ClientForms.Retention;

/// <summary>CP-19 (D-41): opciones del job que quita IP y navegador de los consentimientos (<c>ClientForms:ConsentRetention</c>).</summary>
public sealed class FormConsentRetentionOptions
{
    public const string SectionName = "ClientForms:ConsentRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: cuenta por oficina y lo escribe en el log, sin cambiar nada. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Años tras el fin de la cuenta (la purga de la oficina).</summary>
    public int RetentionYears { get; set; } = 7;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Resultado de una vuelta: modo y filas por oficina (contadas en simulación, reducidas en real).</summary>
public sealed record FormConsentRetentionRun(bool DryRun, IReadOnlyDictionary<Guid, int> ByTenant);

/// <summary>
/// CP-19 (D-41): el consentimiento de un formulario sobrevive a la purga como prueba (aviso, texto, hash y fecha). Pasado el
/// plazo, se quitan la IP y el navegador. Una oficina por transacción; empieza en simulación.
/// </summary>
public sealed class FormConsentRetentionJob(
    IServiceScopeFactory scopes,
    IOptionsMonitor<FormConsentRetentionOptions> options,
    ILogger<FormConsentRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "client-forms-consent-retention";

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
                    logger.LogError(ex, "Form consent retention failed; will retry next interval.");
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

    public async Task<FormConsentRetentionRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var cutoff = Clock.GetUtcNow().UtcDateTime.AddYears(-Math.Max(1, options.CurrentValue.RetentionYears));
        List<(Guid TenantId, int Count)> expired;
        using (var scope = scopes.CreateScope())
            expired =
            [
                .. (
                    await Expired(scope.ServiceProvider.GetRequiredService<TasksDbContext>(), cutoff)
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
                    "Form consent retention dry run: would drop IP and browser from {Count} consents of purged tenant {TenantId}.",
                    count,
                    tenantId
                );
                continue;
            }

            // Una oficina por transacción: un fallo no deja a medias a la siguiente.
            try
            {
                using var scope = scopes.CreateScope();
                var reduced = await Expired(scope.ServiceProvider.GetRequiredService<TasksDbContext>(), cutoff)
                    .Where(c => c.TenantId == tenantId)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(c => c.ClientIp, string.Empty).SetProperty(c => c.UserAgent, string.Empty),
                        ct
                    );
                if (reduced > 0)
                    byTenant[tenantId] = reduced;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Form consent retention failed for tenant {TenantId}.", tenantId);
            }
        }

        if (byTenant.Count > 0)
            logger.LogInformation(
                "Form consent retention {Mode}: {Rows} consents of {Tenants} purged tenants.",
                dryRun ? "dry run" : "reduced",
                byTenant.Values.Sum(),
                byTenant.Count
            );
        return new FormConsentRetentionRun(dryRun, byTenant);
    }

    // Solo consentimientos de oficinas purgadas, vencidos y que aún guardan IP o navegador (vacío = ya quitados).
    private static IQueryable<FormConsentRecord> Expired(TasksDbContext db, DateTime cutoff) =>
        db
            .FormConsentRecords.IgnoreQueryFilters()
            .Where(c =>
                c.TenantPurgedAtUtc != null && c.TenantPurgedAtUtc < cutoff && (c.ClientIp != "" || c.UserAgent != "")
            );
}
