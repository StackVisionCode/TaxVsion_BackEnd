using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.RecycleBin;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.CustomerAccess;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Permissions;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.RateLimiting;
using TaxVision.CloudStorage.Domain.Sharing;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra los archivos de la oficina purgada (objetos en el almacenamiento y filas), sus carpetas, enlaces,
/// cuota, conexiones a la nube y proyecciones. Quedan los recibos y facturas de TaxOffix (excepción legal), los
/// archivos bajo legal hold y los avisos DMCA (registros legales, decisión del dueño).
/// </summary>
/// <remarks>
/// Orden: primero los objetos, después las filas y el acuse en la transacción con outbox. Las filas son la lista de
/// pendientes: si el almacenamiento falla no se borra ninguna fila y el reintento vuelve a recorrerlas. Borrar un
/// objeto que ya no está no falla, así que repetir es inofensivo. Al revés, una caída tras borrar las filas dejaría
/// objetos huérfanos sin rastro.
/// </remarks>
public sealed class CloudStorageTenantPurgeParticipant(
    CloudStorageDbContext db,
    IObjectStorage storage,
    IMultipartUploadStorage multipartStorage,
    IOptions<CloudStorageOptions> options
) : ITenantPurgeParticipant
{
    public const string ServiceName = "CloudStorage";

    public string Service => ServiceName;

    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(FileObject),
        typeof(HeldFile),
        typeof(StorageReservation),
        typeof(Folder),
        typeof(ShareLink),
        typeof(StorageAccessLog),
        typeof(CustomerDocumentAccessRule),
        typeof(CustomerAccessRuleAudit),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(CloudConnectionAuditEntry),
        typeof(CloudProviderOAuthState),
        typeof(TenantCloudConnection),
        typeof(TenantCloudFileCopy),
        typeof(TenantCloudFolder),
        typeof(TenantExternalDriveAccess),
        typeof(TenantStoragePolicy),
        typeof(TenantStorageLimit),
        typeof(UploadSizePolicy),
        typeof(UploadSizePolicyAudit),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
    ];

    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string> { [typeof(DmcaNotice)] = TenantPurgeLegalExceptions.LegalRecords };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var settings = options.Value;
        var files = await PurgeableFiles(tenantId).AsNoTracking().ToListAsync(ct);

        var deletedFiles = 0;
        foreach (var file in files)
        {
            var exists =
                file.EffectiveStatus != FileStatus.PendingUpload
                && await storage.ExistsAsync(StoredObjectLocation.BucketFor(file, settings), file.ObjectKey, ct);
            await RecycleBinPurger.DeleteStoredObjectAsync(
                file,
                settings,
                storage,
                multipartStorage,
                allVersions: true,
                ct
            );
            if (exists)
                deletedFiles++;
        }

        // Los que esperan espacio también se van.
        var heldKeys = await PurgeableHeldFiles(tenantId).Select(h => h.ObjectKey).ToListAsync(ct);
        foreach (var key in heldKeys)
        {
            await storage.DeleteAllVersionsAsync(settings.HeldBucket, key, ct);
            deletedFiles++;
        }

        var deleted = 0;
        deleted += await PurgeableHeldFiles(tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .StorageReservations.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<ShareRecipient>()
            .Where(r => db.ShareLinks.IgnoreQueryFilters().Any(l => l.Id == r.ShareLinkId && l.TenantId == tenantId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.ShareLinks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await PurgeableFiles(tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.Folders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.AccessLogs.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerDocumentAccessRules.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAccessRuleAudits.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // Solo la copia local: no se revoca el OAuth ni se tocan los archivos en la nube de la oficina.
        deleted += await db
            .CloudConnectionAuditEntries.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CloudProviderOAuthStates.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CloudFileCopies.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.CloudFolders.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .ExternalDriveAccesses.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CloudConnections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .StoragePolicies.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .StorageLimits.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UploadSizePolicies.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UploadSizePolicyAudits.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAssignmentProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<TenantTimeZoneProjection>()
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        // Lo que queda en espera solo pueden ser recibos de TaxOffix.
        var receiptsKept =
            await db
                .Files.IgnoreQueryFilters()
                .AnyAsync(
                    f =>
                        f.TenantId == tenantId
                        && (f.FolderType == FolderType.SaaSReceipts || f.OwnerType == OwnerType.SaaSPayment),
                    ct
                ) || await db.HeldFiles.IgnoreQueryFilters().AnyAsync(h => h.TenantId == tenantId, ct);

        // Avisos DMCA y archivos bajo legal hold: registros legales que se conservan.
        var legalKept =
            await db.DmcaNotices.IgnoreQueryFilters().AnyAsync(n => n.TenantId == tenantId, ct)
            || await db.Files.IgnoreQueryFilters().AnyAsync(f => f.TenantId == tenantId && f.IsLegalHeld, ct);

        List<string> retained = [];
        if (receiptsKept)
            retained.Add(TenantPurgeLegalExceptions.TaxOffixSaasReceipts);
        if (legalKept)
            retained.Add(TenantPurgeLegalExceptions.LegalRecords);
        return new TenantPurgeOutcome(deleted, deletedFiles, retained);
    }

    // Archivos que se van: no son recibos ni facturas de TaxOffix y no están bajo legal hold (DMCA o retención).
    private IQueryable<FileObject> PurgeableFiles(Guid tenantId) =>
        db
            .Files.IgnoreQueryFilters()
            .Where(f =>
                f.TenantId == tenantId
                && !f.IsLegalHeld
                && f.FolderType != FolderType.SaaSReceipts
                && f.OwnerType != OwnerType.SaaSPayment
            );

    private IQueryable<HeldFile> PurgeableHeldFiles(Guid tenantId) =>
        db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h =>
                h.TenantId == tenantId
                && h.FolderType != FolderType.SaaSReceipts
                && h.OwnerType != OwnerType.SaaSPayment
            );
}
