using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// Avisos de espacio a la oficina: al dueño y a quien tiene las alertas de almacenamiento. CloudStorage ya decide cuándo
/// (una vez por nivel, lo que espera como mucho cada hora); aquí solo se arma y se entrega. Los clientes nunca los ven.
/// </summary>
public sealed class StorageSpaceAlertSender(
    NotificationDispatcher dispatcher,
    IRecipientResolver resolver,
    IUserEmailResolver emails,
    IScribeRenderClient scribe,
    IRecipientLocale locales,
    PushLinks links
)
{
    public async Task<string> StorageUrlAsync(Guid tenantId, CancellationToken ct) =>
        $"{await links.StaffBaseAsync(tenantId, ct)}/storage";

    /// <summary>Campana, correo y, si el aviso lo pide, push.</summary>
    public async Task SendAsync(OfficeAdminAlert alert, string correlationId, CancellationToken ct) =>
        await new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlationId).SendAsync(
            alert,
            await RecipientsAsync(alert.TenantId, ct),
            ct
        );

    public async Task SendInAppAsync(NotificationIntent intent, CancellationToken ct)
    {
        foreach (var userId in await RecipientsAsync(intent.TenantId, ct))
            await dispatcher.DispatchAsync(intent with { Target = new NotificationTarget(userId) }, ct);
    }

    private Task<IReadOnlyList<Guid>> RecipientsAsync(Guid tenantId, CancellationToken ct) =>
        OfficeAlertRecipients.ResolveOwnerAndSubscribersAsync(
            tenantId,
            NotificationPermissions.StorageAlerts,
            new RecipientValidation(
                RequiredCapability: CloudStoragePermissions.SettingsManage,
                RequiredModule: PermissionModuleMap.ModuleFor(CloudStoragePermissions.SettingsManage)
            ),
            resolver,
            ct
        );

    /// <summary>"4.8 GB", "120 MB" o "1 MB" como mínimo: igual en los dos idiomas.</summary>
    public static string Size(long bytes)
    {
        const double mb = 1024 * 1024;
        var size = Math.Max(0, bytes);
        var (value, unit) =
            size >= 1024 * 1024 * mb ? (size / (1024 * 1024 * mb), "TB")
            : size >= 1024 * mb ? (size / (1024 * mb), "GB")
            : size == 0 ? (0, "MB")
            : (Math.Max(1, Math.Round(size / mb)), "MB");
        return $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {unit}";
    }
}

/// <summary>El uso llegó al 80, 95 o 100 %.</summary>
public static class StorageUsageLevelReachedConsumer
{
    public const string AlmostFullEmailKey = "storage.almost_full.v1";
    public const string FullEmailKey = "storage.full.v1";
    private const string SourceEventType = "cloudstorage.storage_usage_level_reached.v1";

    public static async Task Handle(
        StorageUsageLevelReachedIntegrationEvent evt,
        StorageSpaceAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var available = evt.MaxBytes - evt.UsedBytes - evt.ReservedBytes;
            var percent =
                evt.MaxBytes <= 0 ? 100 : Math.Min(100, (evt.UsedBytes + evt.ReservedBytes) * 100 / evt.MaxBytes);
            var parameters = new Dictionary<string, string>
            {
                ["percent"] = percent.ToString(CultureInfo.InvariantCulture),
                ["available"] = StorageSpaceAlertSender.Size(available),
                ["max"] = StorageSpaceAlertSender.Size(evt.MaxBytes),
            };

            if (evt.LevelPercent < 95)
            {
                await sender.SendInAppAsync(
                    new NotificationIntent(
                        NotificationKinds.CloudStorageRunningLow,
                        evt.TenantId,
                        new NotificationTarget(),
                        evt.EventId,
                        SourceEventType,
                        evt.OccurredOn,
                        correlation.CorrelationId,
                        InApp: new InAppContent(Params: parameters)
                    ),
                    ct
                );
                return;
            }

            var isFull = evt.LevelPercent >= 100;
            await sender.SendAsync(
                new OfficeAdminAlert(
                    evt.TenantId,
                    evt.EventId,
                    SourceEventType,
                    evt.OccurredOn,
                    isFull ? NotificationKinds.CloudStorageFull : NotificationKinds.CloudStorageAlmostFull,
                    isFull ? FullEmailKey : AlmostFullEmailKey,
                    new Dictionary<string, object?>
                    {
                        ["max_label"] = StorageSpaceAlertSender.Size(evt.MaxBytes),
                        ["used_label"] = StorageSpaceAlertSender.Size(evt.UsedBytes),
                        ["reserved_label"] = StorageSpaceAlertSender.Size(evt.ReservedBytes),
                        ["available_label"] = StorageSpaceAlertSender.Size(available),
                        ["storage_url"] = await sender.StorageUrlAsync(evt.TenantId, ct),
                    },
                    parameters,
                    WithPush: true
                ),
                correlation.CorrelationId,
                ct
            );
        }
    }
}

/// <summary>Firmas, documentos o grabaciones que no cupieron: qué espera, desde cuándo y que no se perdió.</summary>
public static class HeldFilesWaitingConsumer
{
    public const string EmailKey = "storage.files_waiting.v1";

    public static async Task Handle(
        HeldFilesWaitingIntegrationEvent evt,
        StorageSpaceAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var available = Math.Max(0, evt.MaxBytes - evt.UsedBytes - evt.ReservedBytes);
            var missing = StorageSpaceAlertSender.Size(Math.Max(1, evt.WaitingBytes - available));
            var variables = new Dictionary<string, object?>
            {
                ["waiting_since"] = ScribeDates.Instant(evt.WaitingSinceUtc),
                ["missing_label"] = missing,
                ["available_label"] = StorageSpaceAlertSender.Size(available),
                ["max_label"] = StorageSpaceAlertSender.Size(evt.MaxBytes),
                ["storage_url"] = await sender.StorageUrlAsync(evt.TenantId, ct),
            };
            // En la plantilla, 0 cuenta como presente: lo que no hay no se manda.
            AddCount(variables, "signature_count", evt.SignatureCount);
            AddCount(variables, "document_count", evt.DocumentCount);
            AddCount(variables, "recording_count", evt.RecordingCount);

            var count = evt.SignatureCount + evt.DocumentCount + evt.RecordingCount;
            await sender.SendAsync(
                new OfficeAdminAlert(
                    evt.TenantId,
                    evt.EventId,
                    "cloudstorage.held_files_waiting.v1",
                    evt.OccurredOn,
                    NotificationKinds.CloudStorageFilesWaiting,
                    EmailKey,
                    variables,
                    new Dictionary<string, string>
                    {
                        ["count"] = count.ToString(CultureInfo.InvariantCulture),
                        ["waiting"] = missing,
                    }
                ),
                correlation.CorrelationId,
                ct
            );
        }
    }

    private static void AddCount(Dictionary<string, object?> variables, string name, int count)
    {
        if (count > 0)
            variables[name] = count;
    }
}

/// <summary>Volvió a haber espacio y todo lo que esperaba se guardó.</summary>
public static class HeldFilesSavedConsumer
{
    public static async Task Handle(
        HeldFilesSavedIntegrationEvent evt,
        StorageSpaceAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
            await sender.SendInAppAsync(
                new NotificationIntent(
                    NotificationKinds.CloudStorageWaitingFilesSaved,
                    evt.TenantId,
                    new NotificationTarget(),
                    evt.EventId,
                    "cloudstorage.held_files_saved.v1",
                    evt.OccurredOn,
                    correlation.CorrelationId,
                    InApp: new InAppContent(
                        Params: new Dictionary<string, string>
                        {
                            ["count"] = evt.FileCount.ToString(CultureInfo.InvariantCulture),
                        }
                    )
                ),
                ct
            );
    }
}

/// <summary>Grabaciones en espera que se borrarán si no hay espacio antes de la fecha.</summary>
public static class HeldRecordingsExpiringConsumer
{
    public const string EmailKey = "storage.recordings_expiring.v1";

    public static async Task Handle(
        HeldRecordingsExpiringIntegrationEvent evt,
        StorageSpaceAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
            await sender.SendAsync(
                new OfficeAdminAlert(
                    evt.TenantId,
                    evt.EventId,
                    "cloudstorage.held_recordings_expiring.v1",
                    evt.OccurredOn,
                    NotificationKinds.CloudStorageRecordingsExpiring,
                    EmailKey,
                    new Dictionary<string, object?>
                    {
                        ["file_count"] = evt.FileCount,
                        ["deletes_at"] = ScribeDates.Instant(evt.DeletesAtUtc),
                        ["storage_url"] = await sender.StorageUrlAsync(evt.TenantId, ct),
                    },
                    new Dictionary<string, string>
                    {
                        ["count"] = evt.FileCount.ToString(CultureInfo.InvariantCulture),
                        ["deletesAt"] = evt.DeletesAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    }
                ),
                correlation.CorrelationId,
                ct
            );
    }
}
