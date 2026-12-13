using System.Linq.Expressions;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.RecycleBin;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Purge;

/// <summary>
/// PB-07: "Delete client" en CloudStorage. Borra los archivos del cliente (dueño o relacionado) con todas sus
/// versiones, los que esperan espacio, sus carpetas, enlaces, bitácora de acceso, reglas de acceso y la proyección de
/// asignaciones. Los archivos en legal hold se conservan. Las copias en Drive/OneDrive/Dropbox las borra
/// <c>CloudCopyDeletionSweep</c> al quedar sin archivo.
/// </summary>
/// <remarks>Primero los objetos y después las filas: si el almacenamiento falla, el reintento vuelve a recorrerlas.</remarks>
public sealed class CloudStorageCustomerErasureParticipant(
    CloudStorageDbContext db,
    IObjectStorage storage,
    IMultipartUploadStorage multipartStorage,
    IOptions<CloudStorageOptions> options
) : ICustomerErasureParticipant
{
    public const string ServiceName = "CloudStorage";
    public const string RetainedLegalHold = "LegalHold";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || tenantId == PlatformTenant.Id || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var settings = options.Value;
        var files = await ErasableFiles(tenantId, customerId).AsNoTracking().ToListAsync(ct);
        var limit = await db.StorageLimits.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);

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
            if (limit is not null)
                QuotaRelease.Apply(limit, file);
        }

        var held = await CustomerHeldFiles(tenantId, customerId).AsNoTracking().ToListAsync(ct);
        foreach (var heldFile in held)
        {
            await storage.DeleteAllVersionsAsync(settings.HeldBucket, heldFile.ObjectKey, ct);
            deletedFiles++;
            // Lo que tenía apartado su operación seguía contado como reservado.
            if (limit is not null && heldFile.ReservedBytes > 0)
                limit.Release(heldFile.ReservedBytes);
        }

        var fileIds = files.Select(f => f.Id).ToList();
        var retainedFolders = await db
            .Files.IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && f.IsLegalHeld)
            .Where(CustomerFile(customerId))
            .Select(f => f.FolderId)
            .ToListAsync(ct);
        // Una carpeta con un archivo en legal hold se queda para no dejarlo colgando.
        var folderIds = (
            await db
                .Folders.IgnoreQueryFilters()
                .Where(f => f.TenantId == tenantId && f.OwnerType == OwnerType.Customer && f.OwnerId == customerId)
                .Select(f => f.Id)
                .ToListAsync(ct)
        )
            .Where(id => !retainedFolders.Contains(id))
            .ToList();
        var resources = fileIds.Concat(folderIds).ToList();

        long deleted = 0;
        // Los destinatarios caen en cascada con el enlace.
        deleted += await db
            .ShareLinks.IgnoreQueryFilters()
            .Where(l => l.TenantId == tenantId && resources.Contains(l.ResourceId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .AccessLogs.IgnoreQueryFilters()
            .Where(l => l.TenantId == tenantId && l.FileId != null && fileIds.Contains(l.FileId.Value))
            .ExecuteDeleteAsync(ct);
        deleted += await CustomerHeldFiles(tenantId, customerId).ExecuteDeleteAsync(ct);
        deleted += await db
            .Files.IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && fileIds.Contains(f.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .Folders.IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && folderIds.Contains(f.Id))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerDocumentAccessRules.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAccessRuleAudits.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        IReadOnlyList<string> retained = retainedFolders.Count > 0 ? [RetainedLegalHold] : [];
        return new CustomerErasureOutcome(0, deleted, deletedFiles, retained);
    }

    private static Expression<Func<FileObject, bool>> CustomerFile(Guid customerId) =>
        f => (f.OwnerType == OwnerType.Customer && f.OwnerId == customerId) || f.RelatedCustomerId == customerId;

    private IQueryable<FileObject> ErasableFiles(Guid tenantId, Guid customerId) =>
        db
            .Files.IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && !f.IsLegalHeld)
            .Where(CustomerFile(customerId));

    private IQueryable<HeldFile> CustomerHeldFiles(Guid tenantId, Guid customerId) =>
        db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h => h.TenantId == tenantId && h.OwnerType == OwnerType.Customer && h.OwnerId == customerId);
}
