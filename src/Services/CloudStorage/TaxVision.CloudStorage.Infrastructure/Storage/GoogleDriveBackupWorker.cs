using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.TimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using Wolverine.EntityFrameworkCore;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>Runs tenant-scoped cloud provider backups at the saved local frequency and time.</summary>
public sealed class CloudStorageBackupWorker(
    IServiceScopeFactory scopes,
    ILogger<CloudStorageBackupWorker> logger,
    IJobRunRecorder? recorder = null,
    TimeProvider? clock = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "cloudstorage-backup";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                    JobName,
                    clock ?? TimeProvider.System,
                    async token =>
                    {
                        await RunDueBackupsAsync(token);
                        await SweepGracesAsync(token);
                    },
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Cloud storage backup scheduler iteration failed.");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

    private async Task RunDueBackupsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CloudStorageDbContext>();
        var nowUtc = DateTime.UtcNow;
        var scheduled = await db
            .StoragePolicies.IgnoreQueryFilters()
            .Where(x =>
                x.Mode == "backup" && x.BackupFrequency != null && x.BackupTime != null && x.BackupTimeZoneId != null
            )
            .Select(x => new
            {
                x.TenantId,
                x.BackupFrequency,
                x.BackupTime,
                x.BackupTimeZoneId,
                x.LastBackupAtUtc,
            })
            .ToListAsync(ct);

        foreach (var item in scheduled)
        {
            if (!IanaTimeZone.TryFindTimeZone(item.BackupTimeZoneId, out var zone))
                continue;
            if (
                !TimeOnly.TryParseExact(
                    item.BackupTime,
                    "HH:mm",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var time
                )
            )
                continue;
            var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            var due = IsDue(item.BackupFrequency!, time, localNow, item.LastBackupAtUtc, zone);
            if (!due)
                continue;

            try
            {
                using var tenantScope = scopes.CreateScope();
                // Sin el módulo o sin External Drive: ni candado ni backup marcado como hecho; corre al reactivar.
                if (!await CanCopyAsync(tenantScope.ServiceProvider, item.TenantId, ct))
                    continue;
                // Una réplica por oficina: si otra ya corre este backup, esta pasada lo salta.
                await using var held = await tenantScope
                    .ServiceProvider.GetRequiredService<SqlTenantBackupLock>()
                    .TryAcquireAsync(item.TenantId, ct);
                if (held is null)
                    continue;
                var ran = await tenantScope
                    .ServiceProvider.GetRequiredService<StoragePolicyDispatcher>()
                    .BackupTenantAsync(item.TenantId, ct);
                if (!ran)
                    continue;
                var freshDb = tenantScope.ServiceProvider.GetRequiredService<CloudStorageDbContext>();
                var policy = await freshDb
                    .StoragePolicies.IgnoreQueryFilters()
                    .SingleOrDefaultAsync(x => x.TenantId == item.TenantId, ct);
                if (policy is not null && policy.Mode == "backup")
                {
                    policy.MarkBackupCompleted(nowUtc);
                    await freshDb.SaveChangesAsync(ct);
                }
                logger.LogInformation("Cloud provider backup completed for tenant {TenantId}.", item.TenantId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(
                    ex,
                    "Cloud provider backup failed for tenant {TenantId}; it will retry.",
                    item.TenantId
                );
            }
        }
    }

    private static async Task<bool> CanCopyAsync(IServiceProvider services, Guid tenantId, CancellationToken ct) =>
        await services
            .GetRequiredService<ITenantEntitlementModulesReader>()
            .HasModuleAsync(tenantId, StoragePolicyDispatcher.RequiredModule, ct)
        && await services.GetRequiredService<ExternalDriveEntitlement>().IsEntitledAsync(tenantId, ct);

    /// <summary>
    /// Gracias de External Drive: aviso 7 días antes, revocación al vencer y avisos pendientes (token rechazado). Una oficina por transacción con
    /// outbox y con el mismo candado por oficina que el respaldo.
    /// </summary>
    private async Task SweepGracesAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        using (var scope = scopes.CreateScope())
            due = await scope
                .ServiceProvider.GetRequiredService<ITenantCloudConnectionRepository>()
                .ListTenantsDueForSweepAsync(DateTime.UtcNow, ct);
        foreach (var tenantId in due)
        {
            try
            {
                await SweepTenantAsync(tenantId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(
                    ex,
                    "External Drive grace sweep failed for tenant {TenantId}; it will retry.",
                    tenantId
                );
            }
        }
    }

    private async Task SweepTenantAsync(Guid tenantId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await using var held = await scope
            .ServiceProvider.GetRequiredService<SqlTenantBackupLock>()
            .TryAcquireAsync(tenantId, ct);
        if (held is null)
            return;
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<CloudStorageDbContext>>();
        var correlation = Guid.NewGuid().ToString("N");
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(ct);
        var notices = await scope
            .ServiceProvider.GetRequiredService<CloudConnectionLifecycle>()
            .SweepGraceAsync(tenantId, DateTime.UtcNow, ct);
        foreach (var notice in notices)
            switch (notice.ToPublishedEvent(correlation))
            {
                case CloudConnectionReviewRequiredIntegrationEvent review:
                    await outbox.PublishAsync(review);
                    break;
                case CloudConnectionStateChangedIntegrationEvent changed:
                    await outbox.PublishAsync(changed);
                    break;
            }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }

    private static bool IsDue(
        string frequency,
        TimeOnly scheduledTime,
        DateTime localNow,
        DateTime? lastBackupUtc,
        TimeZoneInfo zone
    )
    {
        if (TimeOnly.FromDateTime(localNow) < scheduledTime)
            return false;
        if (lastBackupUtc is null)
            return true;
        var lastLocal = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(lastBackupUtc.Value, DateTimeKind.Utc),
            zone
        );
        return frequency switch
        {
            "daily" => lastLocal.Date < localNow.Date,
            "weekly" => StartOfWeek(lastLocal.Date) < StartOfWeek(localNow.Date),
            "monthly" => lastLocal.Year < localNow.Year
                || lastLocal.Year == localNow.Year && lastLocal.Month < localNow.Month,
            _ => false,
        };
    }

    private static DateTime StartOfWeek(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
