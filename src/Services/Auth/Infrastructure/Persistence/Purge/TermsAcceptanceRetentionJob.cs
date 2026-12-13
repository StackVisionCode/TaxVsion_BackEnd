using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Infrastructure.Persistence.Purge;

/// <summary>CP-19 (D-41): opciones del job que quita IP y navegador de las aceptaciones de los Términos (<c>Auth:TermsAcceptanceRetention</c>).</summary>
public sealed class TermsAcceptanceRetentionOptions
{
    public const string SectionName = "Auth:TermsAcceptanceRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: cuenta por oficina y lo escribe en el log, sin cambiar nada. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Años tras el fin de la cuenta (la purga de la oficina).</summary>
    public int RetentionYears { get; set; } = 7;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Resultado de una vuelta: modo y filas por oficina (contadas en simulación, reducidas en real).</summary>
public sealed record TermsAcceptanceRetentionRun(bool DryRun, IReadOnlyDictionary<Guid, int> ByTenant);

/// <summary>
/// CP-19 (D-41): la aceptación de los Términos sobrevive a la purga como prueba (versión, hash del texto y fecha). Pasado el
/// plazo, se quitan la IP y el navegador. Una oficina por transacción; empieza en simulación.
/// </summary>
public sealed class TermsAcceptanceRetentionJob(
    IServiceScopeFactory scopes,
    IOptionsMonitor<TermsAcceptanceRetentionOptions> options,
    ILogger<TermsAcceptanceRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "auth-terms-acceptance-retention";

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
                    logger.LogError(ex, "Terms acceptance retention failed; will retry next interval.");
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

    public async Task<TermsAcceptanceRetentionRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var cutoff = Clock.GetUtcNow().UtcDateTime.AddYears(-Math.Max(1, options.CurrentValue.RetentionYears));
        List<(Guid TenantId, int Count)> expired;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var ofOffices = await ExpiredOffices(db, cutoff)
                .GroupBy(c => c.TenantId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct);
            var ofPeople = await ExpiredPeople(db, cutoff)
                .GroupBy(c => c.TenantId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct);
            expired = [.. ofOffices.Concat(ofPeople).GroupBy(g => g.Key).Select(g => (g.Key, g.Sum(row => row.Count)))];
        }

        var byTenant = new Dictionary<Guid, int>();
        foreach (var (tenantId, count) in expired)
        {
            if (dryRun)
            {
                byTenant[tenantId] = count;
                logger.LogInformation(
                    "Terms acceptance retention dry run: would drop IP and browser from {Count} terms acceptances of purged tenant {TenantId}.",
                    count,
                    tenantId
                );
                continue;
            }

            // Una oficina por transacción: un fallo no deja a medias a la siguiente.
            try
            {
                using var scope = scopes.CreateScope();
                var reduced = await ReduceAsync(
                    scope.ServiceProvider.GetRequiredService<AuthDbContext>(),
                    tenantId,
                    cutoff,
                    ct
                );
                if (reduced > 0)
                    byTenant[tenantId] = reduced;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Terms acceptance retention failed for tenant {TenantId}.", tenantId);
            }
        }

        if (byTenant.Count > 0)
            logger.LogInformation(
                "Terms acceptance retention {Mode}: {Rows} terms acceptances of {Tenants} purged tenants.",
                dryRun ? "dry run" : "reduced",
                byTenant.Values.Sum(),
                byTenant.Count
            );
        return new TermsAcceptanceRetentionRun(dryRun, byTenant);
    }

    // Las de la oficina y las de sus personas (F0-18), en la misma transacción.
    private static Task<int> ReduceAsync(AuthDbContext db, Guid tenantId, DateTime cutoff, CancellationToken ct) =>
        db
            .Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var reduced = await ExpiredOffices(db, cutoff)
                    .Where(c => c.TenantId == tenantId)
                    .ExecuteUpdateAsync(
                        s =>
                            s.SetProperty(c => c.AcceptedFromIp, (string?)null)
                                .SetProperty(c => c.UserAgent, (string?)null),
                        ct
                    );
                reduced += await ExpiredPeople(db, cutoff)
                    .Where(c => c.TenantId == tenantId)
                    .ExecuteUpdateAsync(
                        s =>
                            s.SetProperty(c => c.AcceptedFromIp, (string?)null)
                                .SetProperty(c => c.UserAgent, (string?)null)
                                .SetProperty(c => c.DeviceName, (string?)null),
                        ct
                    );
                await transaction.CommitAsync(ct);
                return reduced;
            });

    // Solo aceptaciones de oficinas purgadas, vencidas y que aún guardan IP o navegador.
    private static IQueryable<TenantTermsAcceptance> ExpiredOffices(AuthDbContext db, DateTime cutoff) =>
        db
            .TenantTermsAcceptances.IgnoreQueryFilters()
            .Where(c =>
                c.TenantPurgedAtUtc != null
                && c.TenantPurgedAtUtc < cutoff
                && (c.AcceptedFromIp != null || c.UserAgent != null)
            );

    private static IQueryable<UserTermsAcceptance> ExpiredPeople(AuthDbContext db, DateTime cutoff) =>
        db
            // IgnoreQueryFilters: el plazo se revisa en todas las oficinas ya purgadas
            .UserTermsAcceptances.IgnoreQueryFilters()
            .Where(c =>
                c.TenantPurgedAtUtc != null
                && c.TenantPurgedAtUtc < cutoff
                && (c.AcceptedFromIp != null || c.UserAgent != null || c.DeviceName != null)
            );
}
