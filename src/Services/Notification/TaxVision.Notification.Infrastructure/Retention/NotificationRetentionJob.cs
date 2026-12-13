using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Platform.Ops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TaxVision.Notification.Infrastructure.Retention;

internal sealed class NotificationRetentionJob(
    IServiceProvider serviceProvider,
    INotificationRetentionLock retentionLock,
    IOptions<NotificationRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationRetentionJob> logger,
    IJobRunRecorder? recorder = null
) : BackgroundService
{
    /// <summary>Nombre del job en el registro de corridas (V2-F8-L02).</summary>
    public const string JobName = "notification-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("NotificationRetentionJob is disabled.");
            return;
        }

        var lifetime = serviceProvider.GetRequiredService<IHostApplicationLifetime>();
        await lifetime.WaitForApplicationStartedAsync(stoppingToken);

        await RunOnceAsync(settings, stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(settings.IntervalHours), timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await RunOnceAsync(settings, stoppingToken);
    }

    private async Task RunOnceAsync(NotificationRetentionOptions settings, CancellationToken ct)
    {
        try
        {
            await (recorder ?? NullJobRunRecorder.Instance).RunRecordedAsync(
                JobName,
                timeProvider,
                token => PurgeAsync(settings, token),
                ct
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "NotificationRetentionJob iteration failed.");
        }
    }

    private async Task PurgeAsync(NotificationRetentionOptions settings, CancellationToken ct)
    {
        await using var handle = await retentionLock.TryAcquireAsync(TimeSpan.FromMinutes(settings.LockMinutes), ct);
        if (handle is null)
        {
            logger.LogDebug("NotificationRetentionJob skipped because another instance owns the lock.");
            return;
        }

        await using var scope = serviceProvider.CreateAsyncScope();
        var purger = scope.ServiceProvider.GetRequiredService<NotificationLogRetentionPurger>();
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var cutoffUtc = nowUtc.AddMonths(-settings.RetentionMonths);
        var purged = await purger.PurgeAsync(cutoffUtc, settings.BatchSize, ct);
        logger.LogInformation(
            "NotificationRetentionJob purged {PurgedCount} notification log(s) older than {CutoffUtc}.",
            purged,
            cutoffUtc
        );

        var bodies = scope.ServiceProvider.GetRequiredService<OutboundEmailBodyRetentionPurger>();
        var cleared = await bodies.ClearBodiesAsync(
            nowUtc.AddDays(-settings.EmailBodyRetentionDays),
            settings.BatchSize,
            ct
        );
        logger.LogInformation("NotificationRetentionJob cleared the body of {ClearedCount} sent email(s).", cleared);

        var devices = scope.ServiceProvider.GetRequiredService<PushDeviceTokenRetentionPurger>();
        var deactivated = await devices.DeactivateIdleAsync(
            nowUtc.AddDays(-settings.PushIdleDays),
            nowUtc,
            settings.BatchSize,
            ct
        );
        var deleted = await devices.DeleteRevokedAsync(
            nowUtc.AddDays(-settings.PushRevokedRetentionDays),
            settings.BatchSize,
            ct
        );
        logger.LogInformation(
            "NotificationRetentionJob deactivated {DeactivatedCount} idle and deleted {DeletedCount} revoked push device(s).",
            deactivated,
            deleted
        );
    }
}
