using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Api.Jobs;

/// <summary>D-117 (CP-14): opciones del borrado de altas sin terminar (<c>Onboarding:IncompleteSignupPurge</c>).</summary>
public sealed class IncompleteSignupPurgeOptions
{
    public const string SectionName = "Onboarding:IncompleteSignupPurge";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: solo cuenta y lo escribe en el log, sin borrar. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Días después de vencer. El alta vence a los pocos minutos de crearse, así que se cuenta desde su creación.</summary>
    public int RetentionDays { get; set; } = 90;

    public int IntervalHours { get; set; } = 24;

    public int BatchSize { get; set; } = 200;
}

/// <summary>Resultado de una vuelta: altas por borrar, borradas y fallidas.</summary>
public sealed record IncompleteSignupPurgeRun(bool DryRun, int Due, int Deleted, int Failed);

/// <summary>
/// D-117 (CP-14): borra las altas vencidas pasado el plazo, con sus reservas de código y de subdominio. Las que
/// tienen un pago, una oficina o un usuario se conservan. Un alta por transacción.
/// </summary>
public sealed class IncompleteSignupPurgeJob(
    IServiceScopeFactory scopes,
    IOptions<IncompleteSignupPurgeOptions> options,
    ILogger<IncompleteSignupPurgeJob> logger,
    TimeProvider? clock = null
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromHours(Math.Max(1, settings.IntervalHours)));
        do
        {
            try
            {
                var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
                await RunOnceAsync(now, settings.DryRun, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Incomplete sign-up purge failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<IncompleteSignupPurgeRun> RunOnceAsync(DateTime nowUtc, bool dryRun, CancellationToken ct)
    {
        var settings = options.Value;
        var cutoff = nowUtc.AddDays(-Math.Max(1, settings.RetentionDays));
        var batchSize = Math.Clamp(settings.BatchSize, 1, 1000);
        var (skip, due, deleted, failed) = (0, 0, 0, 0);
        while (!ct.IsCancellationRequested)
        {
            List<Guid> batch;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
                batch = await Due(db, cutoff)
                    .OrderBy(o => o.Id)
                    .Skip(skip)
                    .Take(batchSize)
                    .Select(o => o.Id)
                    .ToListAsync(ct);
            }

            if (batch.Count == 0)
                break;
            due += batch.Count;
            if (dryRun)
            {
                skip += batch.Count;
                continue;
            }

            var deletedInBatch = 0;
            foreach (var id in batch)
            {
                if (await DeleteAsync(id, cutoff, ct))
                    deletedInBatch++;
                else
                    failed++;
            }

            deleted += deletedInBatch;
            // Lo que falló sigue en la consulta: se salta para no repetirlo en esta vuelta.
            skip += batch.Count - deletedInBatch;
        }

        if (dryRun)
            logger.LogInformation(
                "Incomplete sign-up purge (dry run): {Due} expired sign-up(s) older than {Days} days would be deleted.",
                due,
                settings.RetentionDays
            );
        else if (due > 0)
            logger.LogInformation(
                "Incomplete sign-up purge: {Deleted} expired sign-up(s) deleted, {Failed} failed.",
                deleted,
                failed
            );

        return new IncompleteSignupPurgeRun(dryRun, due, deleted, failed);
    }

    private async Task<bool> DeleteAsync(Guid id, DateTime cutoff, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            // Se vuelve a mirar la regla: un pago tardío pudo llegar entre la lectura y el borrado.
            var onboarding = await Due(db, cutoff)
                .Include(o => o.CodeReservations)
                .SingleOrDefaultAsync(o => o.Id == id, ct);
            if (onboarding is null)
                return true;

            // IgnoreQueryFilters: job sin oficina; la reserva de subdominio guarda el correo de quien se registraba.
            var reservations = await db
                .OnboardingSubdomainReservations.IgnoreQueryFilters()
                .Where(r => r.OnboardingId == id)
                .ToListAsync(ct);
            db.OnboardingSubdomainReservations.RemoveRange(reservations);
            db.TenantOnboardings.Remove(onboarding);
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Incomplete sign-up {OnboardingId} could not be deleted.", id);
            return false;
        }
    }

    // IgnoreQueryFilters: job sin oficina que recorre las altas de todos.
    private static IQueryable<TenantOnboarding> Due(AuthDbContext db, DateTime cutoff) =>
        db
            .TenantOnboardings.IgnoreQueryFilters()
            .Where(o =>
                o.Status == TenantOnboardingStatus.Expired
                && o.CreatedAtUtc < cutoff
                && o.PaymentCompletedAtUtc == null
                && o.ReceiptFileId == null
                && o.TenantId == null
                && o.UserId == null
            );
}
