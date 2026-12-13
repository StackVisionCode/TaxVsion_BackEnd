using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.Ops;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>CP-18 (D-41): opciones del job que retira la evidencia de moderación y los expedientes DMCA.</summary>
public sealed class ModerationEvidenceRetentionOptions
{
    public const string SectionName = "CloudStorage:ModerationEvidenceRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>Simulación: cuenta y lo escribe en el log, sin cambiar nada. Lo apaga el dueño.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Días desde la decisión de moderación o el último movimiento del expediente DMCA (3 años).</summary>
    public int RetentionDays { get; set; } = 1095;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Resultado de una vuelta: archivos, expedientes DMCA y casos de moderación (contados o retirados).</summary>
public sealed record ModerationEvidenceRetentionRun(
    bool DryRun,
    int EvidenceFiles,
    int DmcaNotices,
    int ModerationCases = 0
);

/// <summary>
/// CP-18 (D-41): pasado el plazo, la evidencia de moderación pierde el legal hold de TaxOffix y va a la papelera ya
/// vencida (la purga la borra con todas sus versiones); el expediente DMCA se borra y su archivo sigue el mismo camino.
/// Una unidad por transacción; empieza en simulación.
/// </summary>
public sealed class ModerationEvidenceRetentionJob(
    IServiceScopeFactory scopes,
    IOptionsMonitor<ModerationEvidenceRetentionOptions> options,
    ILogger<ModerationEvidenceRetentionJob> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    public const string JobName = "cloudstorage-moderation-evidence-retention";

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
                    logger.LogError(ex, "Moderation evidence retention failed; will retry next interval.");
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

    public async Task<ModerationEvidenceRetentionRun> RunAsync(bool dryRun, CancellationToken ct)
    {
        var now = Clock.GetUtcNow().UtcDateTime;
        var retention = TimeSpan.FromDays(Math.Max(1, options.CurrentValue.RetentionDays));
        var cutoff = now - retention;

        List<Guid> noticeIds;
        List<Guid> evidenceIds;
        List<Guid> caseIds;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CloudStorageDbContext>();
            noticeIds = await db
                // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
                .DmcaNotices.IgnoreQueryFilters()
                .Where(n => (n.ResolvedAtUtc ?? n.CounterNoticeSubmittedAtUtc ?? n.RegisteredAtUtc) < cutoff)
                .Select(n => n.Id)
                .ToListAsync(ct);
            // Con un caso abierto (no vence) o cerrado hace poco el archivo se queda.
            var liveCases = db
                // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
                .ModerationCases.IgnoreQueryFilters()
                .Where(c => c.ClosedAtUtc == null || c.ClosedAtUtc >= cutoff);
            evidenceIds = await db
                // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
                .Files.IgnoreQueryFilters()
                .Where(f => f.IsLegalHeld && f.LegalHoldOrigin == LegalHoldOrigin.TaxOffix && f.ScannedAtUtc < cutoff)
                .Where(f => !liveCases.Any(c => c.FileId == f.Id))
                .Select(f => f.Id)
                .ToListAsync(ct);
            // El caso dura al menos lo que su evidencia retenida.
            var liveEvidence = db
                // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
                .Files.IgnoreQueryFilters()
                .Where(f =>
                    f.IsLegalHeld
                    && f.LegalHoldOrigin == LegalHoldOrigin.TaxOffix
                    && (f.ScannedAtUtc == null || f.ScannedAtUtc >= cutoff)
                );
            caseIds = await db
                // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
                .ModerationCases.IgnoreQueryFilters()
                .Where(c => c.ClosedAtUtc < cutoff)
                .Where(c => !liveEvidence.Any(f => f.Id == c.FileId))
                .Select(c => c.Id)
                .ToListAsync(ct);
        }

        if (dryRun)
        {
            if (noticeIds.Count + evidenceIds.Count + caseIds.Count > 0)
                logger.LogInformation(
                    "Moderation evidence retention dry run: would retire {Files} evidence files, {Notices} DMCA notices and {Cases} moderation cases.",
                    evidenceIds.Count,
                    noticeIds.Count,
                    caseIds.Count
                );
            return new ModerationEvidenceRetentionRun(true, evidenceIds.Count, noticeIds.Count, caseIds.Count);
        }

        var notices = 0;
        foreach (var id in noticeIds)
            if (await RunUnitAsync(db => RetireNoticeAsync(db, id, now, retention, ct), id, ct))
                notices++;
        var files = 0;
        foreach (var id in evidenceIds)
            if (await RunUnitAsync(db => RetireEvidenceAsync(db, id, now, retention, ct), id, ct))
                files++;
        var cases = 0;
        foreach (var id in caseIds)
            if (await RunUnitAsync(db => RetireCaseAsync(db, id, now, retention, ct), id, ct))
                cases++;

        if (notices + files + cases > 0)
            logger.LogInformation(
                "Moderation evidence retention retired {Files} evidence files, {Notices} DMCA notices and {Cases} moderation cases.",
                files,
                notices,
                cases
            );
        return new ModerationEvidenceRetentionRun(false, files, notices, cases);
    }

    // Una unidad por transacción: un fallo no deja a medias a la siguiente.
    private async Task<bool> RunUnitAsync(Func<CloudStorageDbContext, Task<bool>> unit, Guid id, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CloudStorageDbContext>();
            if (!await unit(db))
                return false;
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Moderation evidence retention failed for {Id}.", id);
            return false;
        }
    }

    private static async Task<bool> RetireNoticeAsync(
        CloudStorageDbContext db,
        Guid noticeId,
        DateTime now,
        TimeSpan retention,
        CancellationToken ct
    )
    {
        // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
        var notice = await db.DmcaNotices.IgnoreQueryFilters().SingleOrDefaultAsync(n => n.Id == noticeId, ct);
        if (notice is null || !notice.IsExpired(now, retention))
            return false;
        db.DmcaNotices.Remove(notice);
        // El archivo sale solo si ningún otro expediente vigente lo sigue reteniendo.
        var otherNotices = await db
            // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
            .DmcaNotices.IgnoreQueryFilters()
            .Where(n => n.FileId == notice.FileId && n.Id != notice.Id)
            .ToListAsync(ct);
        if (otherNotices.All(n => n.IsExpired(now, retention)))
        {
            // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
            var file = await db.Files.IgnoreQueryFilters().SingleOrDefaultAsync(f => f.Id == notice.FileId, ct);
            file?.RetireDmcaEvidence(now);
        }
        return true;
    }

    private static async Task<bool> RetireEvidenceAsync(
        CloudStorageDbContext db,
        Guid fileId,
        DateTime now,
        TimeSpan retention,
        CancellationToken ct
    )
    {
        // Un caso pudo moverse después de armar la lista.
        // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
        var cases = await db.ModerationCases.IgnoreQueryFilters().Where(c => c.FileId == fileId).ToListAsync(ct);
        if (!cases.All(c => c.IsExpired(now, retention)))
            return false;
        // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
        var file = await db.Files.IgnoreQueryFilters().SingleOrDefaultAsync(f => f.Id == fileId, ct);
        return file is not null && file.RetireModerationEvidence(now, retention).IsSuccess;
    }

    private static async Task<bool> RetireCaseAsync(
        CloudStorageDbContext db,
        Guid caseId,
        DateTime now,
        TimeSpan retention,
        CancellationToken ct
    )
    {
        // IgnoreQueryFilters: retención de plataforma, sin oficina en el contexto.
        var item = await db.ModerationCases.IgnoreQueryFilters().SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (item is null || !item.IsExpired(now, retention))
            return false;
        db.ModerationCases.Remove(item);
        return true;
    }
}
