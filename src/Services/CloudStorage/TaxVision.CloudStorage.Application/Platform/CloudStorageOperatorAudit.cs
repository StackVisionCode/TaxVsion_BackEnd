using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Platform;

/// <summary>
/// V2-F2-L08: acciones de operador que CloudStorage registra en la auditoría de plataforma. Solo con el sello del
/// comando (lo pone la Api para un PlatformAdmin con la auditoría encendida). Es un resumen: el detalle sigue en
/// StorageAccessLogs y en las auditorías propias de cada política. Se arma antes de guardar y se publica después.
/// </summary>
public static class CloudStorageOperatorAudit
{
    public const string SourceService = "CloudStorage";

    public const string FileResource = "File";
    public const string DmcaNoticeResource = "DmcaNotice";
    public const string ModerationPolicyResource = "ContentModerationPolicy";
    public const string UploadSizePolicyResource = "UploadSizePolicy";
    public const string FileTypeResource = "FileType";
    public const string FolderPolicyResource = "FolderPolicy";
    public const string PlatformSettingsResource = "StoragePlatformSettings";
    public const string TenantSettingsResource = "StorageTenantSettings";
    public const string QuotaResource = "StorageQuota";
    public const string SystemFoldersResource = "SystemFolders";
    public const string StagingZoneResource = "StagingZone";
    public const string DriveAppResource = "DriveProviderApp";
    public const string ConnectedDriveResource = "ConnectedDrive";

    public const string ModerationPreviewed = "cloudstorage.moderation.previewed";
    public const string ModerationApproved = "cloudstorage.moderation.approved";
    public const string ModerationRejected = "cloudstorage.moderation.rejected";
    public const string ModerationReported = "cloudstorage.moderation.reported";
    public const string ModerationNcmecReported = "cloudstorage.moderation.ncmec_reported";
    public const string ModerationFileFound = "cloudstorage.moderation.file_found";
    public const string ModerationEvidenceBlocked = "cloudstorage.moderation.evidence_blocked";
    public const string ModerationEvidenceUnblocked = "cloudstorage.moderation.evidence_unblocked";
    public const string ModerationPolicyUpdated = "cloudstorage.moderation_policy.updated";
    public const string FileRescanRequested = "cloudstorage.file.rescan_requested";
    public const string QuotaRecalculated = "cloudstorage.quota.recalculated";
    public const string DmcaTakedownRegistered = "cloudstorage.dmca.takedown_registered";
    public const string DmcaCounterNoticeSubmitted = "cloudstorage.dmca.counter_notice_submitted";
    public const string DmcaFileReinstated = "cloudstorage.dmca.file_reinstated";
    public const string UploadSizePolicySet = "cloudstorage.upload_size_policy.set";
    public const string UploadSizePolicyRemoved = "cloudstorage.upload_size_policy.removed";
    public const string FileTypeUpserted = "cloudstorage.file_type.upserted";
    public const string FolderPolicyUpdated = "cloudstorage.folder_policy.updated";
    public const string PortalUploadSettingsUpdated = "cloudstorage.portal_uploads.updated";
    public const string StorageProviderSet = "cloudstorage.storage_provider.set";
    public const string PublicSharingPolicySet = "cloudstorage.public_sharing.set";
    public const string SharingPolicyUpdated = "cloudstorage.sharing_policy.updated";
    public const string PlatformSettingsUpdated = "cloudstorage.platform_settings.updated";
    public const string SystemFoldersBackfilled = "cloudstorage.system_folders.backfilled";
    public const string StagingOrphansPurged = "cloudstorage.staging_orphans.purged";

    // Apps de Google Drive, OneDrive y Dropbox con las que las oficinas conectan su almacenamiento (sin oficina).
    public const string DriveAppSaved = "cloudstorage.drive_app.saved";
    public const string DriveAppReplaced = "cloudstorage.drive_app.replaced";
    public const string DriveAppTested = "cloudstorage.drive_app.connection_tested";
    public const string DriveAppRemoved = "cloudstorage.drive_app.removed";
    public const string ConnectedDrivesListed = "cloudstorage.connected_drives.listed";
    public const string ConnectedDriveHistoryRead = "cloudstorage.connected_drives.history_read";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? before = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                Before = before,
                After = after,
                Reason = ReasonOf(reason),
                IsSensitiveRead = sensitiveRead,
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría propia.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
