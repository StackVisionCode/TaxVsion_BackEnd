using System.Linq.Expressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

public sealed class FileObjectRepository(CloudStorageDbContext db) : IFileObjectRepository
{
    public void Add(FileObject file) => db.Files.Add(file);

    public void Remove(FileObject file) => db.Files.Remove(file);

    // tenantId ya viene explicito y validado por el caller — sin IgnoreQueryFilters() esta lectura
    // igual queda sujeta al HasQueryFilter fail-closed de EF, que lee TenantContext del scope de DI
    // actual. Para comandos locales despachados por Wolverine (p.ej. ScanFileCommand via
    // bus.PublishAsync), el middleware que popula TenantContext y el handler que resuelve este
    // repositorio pueden correr en scopes de DI distintos, asi que el filtro veria HasTenant=false
    // pese a que el tenant real ya esta disponible como parametro. Mismo patron que
    // ListExpiredUploadsAsync/GetByTokenHashAsync: el parametro explicito ES el limite de
    // autorizacion real, el filtro global es solo defensa en profundidad.
    public Task<FileObject?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        db.Files.IgnoreQueryFilters().SingleOrDefaultAsync(file => file.TenantId == tenantId && file.Id == fileId, ct);

    // UPDLOCK dura hasta el commit solo dentro de una transacción; sin ella no protegería nada.
    public Task<FileObject?> GetForUpdateAsync(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Locked file reads require an open transaction.");

        return db
            .Files.FromSql(
                $"SELECT * FROM [Files] WITH (UPDLOCK, ROWLOCK) WHERE [TenantId] = {tenantId} AND [Id] = {fileId}"
            )
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<FileObject>> ListAsync(
        Guid tenantId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderType? folderType,
        int skip,
        int take,
        bool excludeOwnerMediated,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.TenantId == tenantId
                && file.Status != FileStatus.SoftDeleted
                // Sin filtro explícito, fotos de perfil y pistas crudas de grabación quedan fuera de los listados.
                && (
                    folderType == null
                        ? file.FolderType != FolderType.Avatars && file.FolderType != FolderType.RecordingTracks
                        : file.FolderType == folderType
                )
                && (
                    restrictedCustomerId == null
                    || (file.OwnerType == OwnerType.Customer && file.OwnerId == restrictedCustomerId)
                )
                // ownerType/ownerId: filtro de staff. El portal ya quedo acotado por
                // restrictedCustomerId, asi que ahi estos se ignoran (mismo criterio que ListInFolderAsync).
                && (restrictedCustomerId != null || ownerType == null || file.OwnerType == ownerType)
                && (restrictedCustomerId != null || ownerId == null || file.OwnerId == ownerId)
                // ABAC por asignación (staff sin view_all, flag on): set vacío ⇒ solo recursos no-Customer.
                && (
                    restrictedCustomerId != null
                    || assignedCustomerIds == null
                    || file.OwnerType != OwnerType.Customer
                    || (file.OwnerId != null && assignedCustomerIds.Contains(file.OwnerId.Value))
                )
                // Lo que solo entrega su dueño no existe para una persona (FileReadGate.IsOwnerMediated).
                && (
                    !excludeOwnerMediated
                    || !(
                        (file.OwnerType == OwnerType.Communication && file.FolderType != FolderType.Avatars)
                        || file.FolderType == FolderType.VoiceNotes
                        || file.FolderType == FolderType.VehiclePhotos
                        || file.FolderType == FolderType.SaaSReceipts
                        || file.OwnerType == OwnerType.SaaSPayment
                        || file.SourceResourceType == FileReadGate.NoteResourceType
                        || (file.OwnerType == OwnerType.User && file.FolderType == FolderType.EmailIncoming)
                    )
                )
            )
            .OrderByDescending(file => file.CreatedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    // RBAC Fase 5 — cross-tenant por diseño (ExpiredUploadCleanupService recorre TODOS los
    // tenants en cada corrida), único consumidor de este método. IgnoreQueryFilters() explícito.
    public async Task<IReadOnlyList<FileObject>> ListExpiredUploadsAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .Where(file => file.Status == FileStatus.PendingUpload && file.UploadExpiresAtUtc <= nowUtc)
            .OrderBy(file => file.UploadExpiresAtUtc)
            .Take(take)
            .ToListAsync(ct);

    // Solo el tenant pedido (incluye la papelera); ScanReport solo hace falta para distinguir el bloqueo DMCA.
    public async Task<IReadOnlyList<QuotaFootprintInput>> ListQuotaInputsAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId)
            .Select(file => new QuotaFootprintInput(
                file.Status,
                file.StatusBeforeSoftDelete,
                file.Status == FileStatus.BlockedByPolicy || file.StatusBeforeSoftDelete == FileStatus.BlockedByPolicy
                    ? file.ScanReport
                    : null,
                file.SizeBytes
            ))
            .ToListAsync(ct);

    // Cross-tenant (StuckScanRescueService). Las filas viejas sin ScanQueuedAtUtc miden desde CreatedAtUtc.
    public async Task<IReadOnlyList<FileObject>> ListStuckScansAsync(
        DateTime olderThanUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                (file.Status == FileStatus.PendingScan || file.Status == FileStatus.Scanning)
                && (file.ScanQueuedAtUtc ?? file.CreatedAtUtc) <= olderThanUtc
            )
            .OrderBy(file => file.ScanQueuedAtUtc ?? file.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    // Cross-tenant (FileSourceClaimReconciliationJob). Available ya deja fuera la papelera.
    public async Task<IReadOnlyList<UndeclaredSourceFile>> ListUndeclaredSourceFilesAsync(
        UndeclaredSourceFile? after,
        int take,
        CancellationToken ct
    )
    {
        var query = db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.SourceDeclaredAtUtc == null && file.Status == FileStatus.Available);
        if (after is not null)
        {
            var (tenantId, id) = (after.TenantId, after.Id);
            query = query.Where(file =>
                file.TenantId.CompareTo(tenantId) > 0 || (file.TenantId == tenantId && file.Id.CompareTo(id) > 0)
            );
        }

        return await query
            .OrderBy(file => file.TenantId)
            .ThenBy(file => file.Id)
            .Take(take)
            .Select(file => new UndeclaredSourceFile(file.TenantId, file.Id))
            .ToListAsync(ct);
    }

    // Backfill (barrido de plataforma): tenants con archivos sin carpeta navegable. Cross-tenant intencional.
    public async Task<IReadOnlyList<Guid>> DistinctTenantsWithUnfiledFilesAsync(
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.FolderId == null
                && file.Status != FileStatus.SoftDeleted
                && navigableTypes.Contains(file.FolderType)
            )
            .Select(file => file.TenantId)
            .Distinct()
            .ToListAsync(ct);

    // Backfill (dry-run): tenantId explicito ES el limite, IgnoreQueryFilters() intencional. AsNoTracking: solo lee.
    public async Task<IReadOnlyList<UnfiledFileGroup>> SummarizeUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.TenantId == tenantId
                && file.FolderId == null
                && file.Status != FileStatus.SoftDeleted
                && navigableTypes.Contains(file.FolderType)
            )
            .GroupBy(file => new
            {
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
            })
            .Select(g => new UnfiledFileGroup(g.Key.OwnerType, g.Key.OwnerId, g.Key.FolderType, g.Count()))
            .ToListAsync(ct);

    // Backfill (aplicar): TRACKED a proposito — el handler muta FolderId (MoveToFolder) y lo persiste.
    // tenantId explicito ES el limite, IgnoreQueryFilters() intencional.
    public async Task<IReadOnlyList<FileObject>> NextUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .Where(file =>
                file.TenantId == tenantId
                && file.FolderId == null
                && file.Status != FileStatus.SoftDeleted
                && navigableTypes.Contains(file.FolderType)
            )
            .OrderBy(file => file.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<FileObject>> ListSoftDeletedAsync(
        Guid tenantId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.Status == FileStatus.SoftDeleted)
            .OrderByDescending(file => file.SoftDeletedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    // RBAC Fase 5 — cross-tenant por diseño (RecycleBinPurgeService recorre TODOS los tenants
    // en cada corrida diaria), único consumidor de este método. IgnoreQueryFilters() explícito.
    public async Task<IReadOnlyList<FileObject>> ListPurgeablePastRetentionAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .Where(file => file.Status == FileStatus.SoftDeleted && file.SoftDeleteExpiresAtUtc <= nowUtc)
            .OrderBy(file => file.SoftDeleteExpiresAtUtc)
            .Take(take)
            .ToListAsync(ct);

    private IQueryable<FileObject> FilesInFolder(
        Guid tenantId,
        Guid? folderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter,
        bool excludeOwnerMediated
    )
    {
        var query = db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.TenantId == tenantId
                && file.FolderId == folderId
                && file.Status != FileStatus.SoftDeleted
                && (
                    restrictedCustomerId == null
                    || (file.OwnerType == OwnerType.Customer && file.OwnerId == restrictedCustomerId)
                )
                // Filtro adicional solo-staff (2026-07-20) — jamas se evalua si restrictedCustomerId
                // ya acoto el alcance arriba, portal de cliente siempre gana.
                && (restrictedCustomerId != null || ownerType == null || file.OwnerType == ownerType)
                && (restrictedCustomerId != null || ownerId == null || file.OwnerId == ownerId)
                // ABAC por asignación: staff sin view_all con el flag on; set vacío ⇒ solo no-Customer.
                && (
                    restrictedCustomerId != null
                    || assignedCustomerIds == null
                    || file.OwnerType != OwnerType.Customer
                    || (file.OwnerId != null && assignedCustomerIds.Contains(file.OwnerId.Value))
                )
                && (
                    !excludeOwnerMediated
                    || !(
                        (file.OwnerType == OwnerType.Communication && file.FolderType != FolderType.Avatars)
                        || file.FolderType == FolderType.VoiceNotes
                        || file.FolderType == FolderType.VehiclePhotos
                        || file.FolderType == FolderType.SaaSReceipts
                        || file.OwnerType == OwnerType.SaaSPayment
                        || file.SourceResourceType == FileReadGate.NoteResourceType
                        || (file.OwnerType == OwnerType.User && file.FolderType == FolderType.EmailIncoming)
                    )
                )
            );

        if (filter.FolderTypes is { Count: > 0 } folderTypes)
            query = query.Where(file => folderTypes.Contains(file.FolderType));
        if (filter.TaxYears is { Count: > 0 } years)
            query = query.Where(file => file.TaxYear != null && years.Contains(file.TaxYear.Value));
        if (filter.Statuses is { Count: > 0 } statuses)
            query = query.Where(file => statuses.Contains(file.Status));
        if (filter.Extensions is { Count: > 0 } extensions)
            query = query.Where(BuildExtensionPredicate(extensions));
        return query;
    }

    // OR de EndsWith(".ext") — EF lo traduce a LIKE '%.ext' (colación CI de SQL Server ⇒ no
    // distingue mayúsculas). Se construye a mano para garantizar la traducción con una lista dinámica.
    private static Expression<Func<FileObject, bool>> BuildExtensionPredicate(IReadOnlyList<string> extensions)
    {
        var param = Expression.Parameter(typeof(FileObject), "file");
        var nameProperty = Expression.Property(param, nameof(FileObject.OriginalName));
        var endsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string)])!;
        Expression? body = null;
        foreach (var extension in extensions)
        {
            var pattern = Expression.Constant("." + extension.TrimStart('.'));
            var call = Expression.Call(nameProperty, endsWith, pattern);
            body = body is null ? call : Expression.OrElse(body, call);
        }
        return Expression.Lambda<Func<FileObject, bool>>(body ?? Expression.Constant(true), param);
    }

    private static IOrderedQueryable<FileObject> OrderFiles(IQueryable<FileObject> query, FolderContentsFilter filter)
    {
        var desc = filter.SortDescending;
        var ordered = filter.SortKey switch
        {
            FileSortKey.Modified => desc
                ? query.OrderByDescending(file => file.ScannedAtUtc ?? file.CreatedAtUtc)
                : query.OrderBy(file => file.ScannedAtUtc ?? file.CreatedAtUtc),
            FileSortKey.Size => desc
                ? query.OrderByDescending(file => file.SizeBytes)
                : query.OrderBy(file => file.SizeBytes),
            _ => desc ? query.OrderByDescending(file => file.OriginalName) : query.OrderBy(file => file.OriginalName),
        };
        // Desempate estable por Id para que la paginación no repita/salte filas con valores iguales.
        return desc ? ordered.ThenByDescending(file => file.Id) : ordered.ThenBy(file => file.Id);
    }

    public async Task<IReadOnlyList<FileObject>> ListInFolderAsync(
        Guid tenantId,
        Guid? folderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter,
        int? skip,
        int? take,
        bool excludeOwnerMediated,
        CancellationToken ct
    )
    {
        var query = OrderFiles(
            FilesInFolder(
                tenantId,
                folderId,
                restrictedCustomerId,
                assignedCustomerIds,
                ownerType,
                ownerId,
                filter,
                excludeOwnerMediated
            ),
            filter
        );
        return take is null
            ? await query.ToListAsync(ct)
            : await query.Skip(skip ?? 0).Take(take.Value).ToListAsync(ct);
    }

    public Task<int> CountInFolderAsync(
        Guid tenantId,
        Guid? folderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter,
        bool excludeOwnerMediated,
        CancellationToken ct
    ) =>
        FilesInFolder(
                tenantId,
                folderId,
                restrictedCustomerId,
                assignedCustomerIds,
                ownerType,
                ownerId,
                filter,
                excludeOwnerMediated
            )
            .CountAsync(ct);

    public async Task<IReadOnlyList<FileObject>> ListInFoldersAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.TenantId == tenantId
                && file.FolderId != null
                && folderIds.Contains(file.FolderId.Value)
                && file.Status != FileStatus.SoftDeleted
                && (
                    restrictedCustomerId == null
                    || (file.OwnerType == OwnerType.Customer && file.OwnerId == restrictedCustomerId)
                )
                && (
                    restrictedCustomerId != null
                    || assignedCustomerIds == null
                    || file.OwnerType != OwnerType.Customer
                    || (file.OwnerId != null && assignedCustomerIds.Contains(file.OwnerId.Value))
                )
            )
            .ToListAsync(ct);

    // TRACKED (sin AsNoTracking): el borrado recursivo de carpeta muta el Status de cada archivo.
    public async Task<IReadOnlyList<FileObject>> ListInFoldersForUpdateAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .Where(file =>
                file.TenantId == tenantId
                && file.FolderId != null
                && folderIds.Contains(file.FolderId.Value)
                && file.Status != FileStatus.SoftDeleted
            )
            .ToListAsync(ct);

    public async Task<IReadOnlyList<FileObject>> ListSoftDeletedLooseAsync(
        Guid tenantId,
        int skip,
        int take,
        bool excludeOwnerMediated,
        IReadOnlyCollection<Guid> confirmedByOwner,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file =>
                file.TenantId == tenantId
                && file.Status == FileStatus.SoftDeleted
                && file.DeletedBatchId == null
                // Fotos de perfil y pistas de grabación borradas no se listan (ni se restauran); la purga sí las alcanza.
                && file.FolderType != FolderType.Avatars
                && file.FolderType != FolderType.RecordingTracks
                && (
                    !excludeOwnerMediated
                    || confirmedByOwner.Contains(file.Id)
                    || !(
                        file.OwnerType == OwnerType.Communication
                        || file.FolderType == FolderType.VoiceNotes
                        || file.FolderType == FolderType.VehiclePhotos
                        || file.FolderType == FolderType.SaaSReceipts
                        || file.OwnerType == OwnerType.SaaSPayment
                        || file.SourceResourceType == FileReadGate.NoteResourceType
                        || (file.OwnerType == OwnerType.User && file.FolderType == FolderType.EmailIncoming)
                    )
                )
            )
            .OrderByDescending(file => file.SoftDeletedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<FileObject>> ListSoftDeletedNoteFilesAsync(
        Guid tenantId,
        int take,
        CancellationToken ct
    ) =>
        await SoftDeletedNoteFiles(tenantId)
            .AsNoTracking()
            .OrderByDescending(file => file.SoftDeletedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<FileObject>> ListSoftDeletedByNoteAsync(
        Guid tenantId,
        Guid noteId,
        CancellationToken ct
    ) => await SoftDeletedNoteFiles(tenantId).Where(file => file.SourceResourceId == noteId).ToListAsync(ct);

    private IQueryable<FileObject> SoftDeletedNoteFiles(Guid tenantId) =>
        // IgnoreQueryFilters: la papelera incluye borrados; la oficina va en el predicado.
        db
            .Files.IgnoreQueryFilters()
            .Where(file =>
                file.TenantId == tenantId
                && file.Status == FileStatus.SoftDeleted
                && file.DeletedBatchId == null
                && file.SourceResourceType == FileReadGate.NoteResourceType
            );

    // TRACKED: la restauración de una carpeta revierte el Status de sus archivos.
    public async Task<IReadOnlyList<FileObject>> ListByDeletedBatchAsync(
        Guid tenantId,
        Guid batchId,
        CancellationToken ct
    ) =>
        await db
            .Files.IgnoreQueryFilters()
            .Where(file => file.TenantId == tenantId && file.DeletedBatchId == batchId)
            .ToListAsync(ct);

    public Task<int> CountByDeletedBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct) =>
        db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(file => file.TenantId == tenantId && file.DeletedBatchId == batchId, ct);

    // Mismo patron que el resto del repo: tenantId explicito ES el limite, IgnoreQueryFilters()
    // intencional (callers corren fuera de scope de tenant). Set vacio evita round-trip inutil.
    public async Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    )
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        var rows = await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId && ids.Contains(file.Id))
            .Select(file => new { file.Id, file.OriginalName })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.OriginalName);
    }

    public async Task<IReadOnlyList<FileObject>> ListLiveByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    )
    {
        if (ids.Count == 0)
            return [];
        return await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId && ids.Contains(file.Id) && file.Status != FileStatus.SoftDeleted)
            .ToListAsync(ct);
    }
}

public sealed class FolderRepository(CloudStorageDbContext db) : IFolderRepository
{
    public void Add(Folder folder) => db.Folders.Add(folder);

    public void Remove(Folder folder) => db.Folders.Remove(folder);

    public Task<Folder?> GetAsync(Guid tenantId, Guid folderId, CancellationToken ct) =>
        db
            .Folders.IgnoreQueryFilters()
            .SingleOrDefaultAsync(folder => folder.TenantId == tenantId && folder.Id == folderId, ct);

    private const int SqlDeadlockVictim = 1205;

    // UPDLOCK dura hasta el commit solo dentro de una transacción; sin ella no protegería nada.
    public async Task<Folder?> GetForUpdateAsync(Guid tenantId, Guid folderId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Locked folder reads require an open transaction.");

        try
        {
            return await db
                .Folders.FromSql(
                    $"SELECT * FROM [Folders] WITH (UPDLOCK, ROWLOCK) WHERE [TenantId] = {tenantId} AND [Id] = {folderId}"
                )
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(ct);
        }
        catch (SqlException ex) when (ex.Number == SqlDeadlockVictim)
        {
            throw CloudStorageDbContext.ConcurrencyConflict(ex);
        }
    }

    private IQueryable<Folder> Subfolders(
        Guid tenantId,
        Guid? parentFolderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        bool excludeOwnerMediated
    ) =>
        db
            .Folders.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(folder =>
                folder.TenantId == tenantId
                && folder.ParentFolderId == parentFolderId
                && folder.SoftDeletedAtUtc == null
                && (
                    restrictedCustomerId == null
                    || (folder.OwnerType == OwnerType.Customer && folder.OwnerId == restrictedCustomerId)
                )
                && (restrictedCustomerId != null || ownerType == null || folder.OwnerType == ownerType)
                && (restrictedCustomerId != null || ownerId == null || folder.OwnerId == ownerId)
                // ABAC por asignación: staff sin view_all con el flag on; set vacío ⇒ solo no-Customer.
                && (
                    restrictedCustomerId != null
                    || assignedCustomerIds == null
                    || folder.OwnerType != OwnerType.Customer
                    || (folder.OwnerId != null && assignedCustomerIds.Contains(folder.OwnerId.Value))
                )
                // La carpeta "Voice Notes" se cierra con sus archivos.
                && (!excludeOwnerMediated || folder.Category != FileReadGate.VoiceNotesFolderCategory)
            );

    public async Task<IReadOnlyList<Folder>> ListSubfoldersAsync(
        Guid tenantId,
        Guid? parentFolderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter,
        int? skip,
        int? take,
        bool excludeOwnerMediated,
        CancellationToken ct
    )
    {
        var query = Subfolders(
            tenantId,
            parentFolderId,
            restrictedCustomerId,
            assignedCustomerIds,
            ownerType,
            ownerId,
            excludeOwnerMediated
        );
        var desc = filter.SortDescending;
        // Las carpetas no tienen tamaño: "Size" cae a Name. "Modified" ordena por CreatedAtUtc.
        var ordered =
            filter.SortKey == FileSortKey.Modified
                ? (desc ? query.OrderByDescending(f => f.CreatedAtUtc) : query.OrderBy(f => f.CreatedAtUtc))
                : (desc ? query.OrderByDescending(f => f.Name) : query.OrderBy(f => f.Name));
        var stable = desc ? ordered.ThenByDescending(f => f.Id) : ordered.ThenBy(f => f.Id);
        return take is null
            ? await stable.ToListAsync(ct)
            : await stable.Skip(skip ?? 0).Take(take.Value).ToListAsync(ct);
    }

    public Task<int> CountSubfoldersAsync(
        Guid tenantId,
        Guid? parentFolderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        bool excludeOwnerMediated,
        CancellationToken ct
    ) =>
        Subfolders(
                tenantId,
                parentFolderId,
                restrictedCustomerId,
                assignedCustomerIds,
                ownerType,
                ownerId,
                excludeOwnerMediated
            )
            .CountAsync(ct);

    public async Task<IReadOnlyList<Folder>> ListByPathPrefixAsync(
        Guid tenantId,
        string relativePathPrefix,
        CancellationToken ct
    )
    {
        var prefix = relativePathPrefix + "/";
        return await db
            .Folders.IgnoreQueryFilters()
            .Where(folder =>
                folder.TenantId == tenantId && folder.SoftDeletedAtUtc == null && folder.RelativePath.StartsWith(prefix)
            )
            .ToListAsync(ct);
    }

    public Task<bool> NameExistsUnderParentAsync(
        Guid tenantId,
        Guid? parentFolderId,
        string name,
        OwnerType ownerType,
        Guid? ownerId,
        Guid? excludeFolderId,
        CancellationToken ct
    ) =>
        db
            .Folders.IgnoreQueryFilters()
            .AnyAsync(
                folder =>
                    folder.TenantId == tenantId
                    && folder.ParentFolderId == parentFolderId
                    && folder.Name == name
                    && folder.OwnerType == ownerType
                    && folder.OwnerId == ownerId
                    && folder.SoftDeletedAtUtc == null
                    && folder.Id != (excludeFolderId ?? Guid.Empty),
                ct
            );

    public Task<Folder?> GetByNameUnderParentAsync(
        Guid tenantId,
        Guid? parentFolderId,
        string name,
        OwnerType ownerType,
        Guid? ownerId,
        CancellationToken ct
    ) =>
        db
            .Folders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                folder =>
                    folder.TenantId == tenantId
                    && folder.ParentFolderId == parentFolderId
                    && folder.Name == name
                    && folder.OwnerType == ownerType
                    && folder.OwnerId == ownerId
                    && folder.SoftDeletedAtUtc == null,
                ct
            );

    public Task<Folder?> GetByOwnerAndCategoryAsync(
        Guid tenantId,
        OwnerType ownerType,
        Guid? ownerId,
        string category,
        CancellationToken ct
    ) =>
        db
            .Folders.IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                folder =>
                    folder.TenantId == tenantId
                    && folder.OwnerType == ownerType
                    && folder.OwnerId == ownerId
                    && folder.Category == category,
                ct
            );

    // Mismo patron que FileObjectRepository.GetAsync: GetFolderTreeQuery se despacha via
    // bus.InvokeAsync y el handler puede correr en un scope de DI distinto al que populo
    // TenantContext. tenantId ya viene explicito y validado desde el JWT del controller.
    public async Task<IReadOnlyList<Folder>> ListAllForOwnerScopeAsync(
        Guid tenantId,
        OwnerType? ownerType,
        Guid? ownerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    ) =>
        await db
            .Folders.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(folder =>
                folder.TenantId == tenantId
                && folder.SoftDeletedAtUtc == null
                && (ownerType == null || folder.OwnerType == ownerType)
                && (ownerId == null || folder.OwnerId == ownerId)
                // ABAC por asignación: solo lo aplican los callers que pasan set no-null (staff con flag on).
                && (
                    assignedCustomerIds == null
                    || folder.OwnerType != OwnerType.Customer
                    || (folder.OwnerId != null && assignedCustomerIds.Contains(folder.OwnerId.Value))
                )
            )
            .ToListAsync(ct);

    // ---------- Papelera de carpetas (soft-delete por batch) ----------

    // Raíces borradas (DeletedBatchId == Id) → una entrada por carpeta en la papelera.
    public async Task<IReadOnlyList<Folder>> ListSoftDeletedRootsAsync(
        Guid tenantId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Folders.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(folder =>
                folder.TenantId == tenantId && folder.SoftDeletedAtUtc != null && folder.DeletedBatchId == folder.Id
            )
            .OrderByDescending(folder => folder.SoftDeletedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    // Todas las carpetas de un batch (TRACKED: restaurar/purgar las muta o elimina).
    public async Task<IReadOnlyList<Folder>> ListBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct) =>
        await db
            .Folders.IgnoreQueryFilters()
            .Where(folder => folder.TenantId == tenantId && folder.DeletedBatchId == batchId)
            .ToListAsync(ct);

    // Purga: raíces cuya retención venció (cross-tenant, lo corre el job diario). TRACKED para Remove del batch.
    public async Task<IReadOnlyList<Folder>> ListPurgeableRootsPastRetentionAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Folders.IgnoreQueryFilters()
            .Where(folder =>
                folder.SoftDeletedAtUtc != null
                && folder.DeletedBatchId == folder.Id
                && folder.SoftDeleteExpiresAtUtc <= nowUtc
            )
            .OrderBy(folder => folder.SoftDeleteExpiresAtUtc)
            .Take(take)
            .ToListAsync(ct);

    // Mismo patron que el resto del repo. Set vacio evita round-trip inutil.
    public async Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    )
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        var rows = await db
            .Folders.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(folder => folder.TenantId == tenantId && ids.Contains(folder.Id))
            .Select(folder => new { folder.Id, folder.Name })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Name);
    }
}

public sealed class StorageLimitRepository(CloudStorageDbContext db) : IStorageLimitRepository
{
    public void Add(TenantStorageLimit limit) => db.StorageLimits.Add(limit);

    public Task<TenantStorageLimit?> GetAsync(Guid tenantId, CancellationToken ct) =>
        db.StorageLimits.IgnoreQueryFilters().SingleOrDefaultAsync(limit => limit.TenantId == tenantId, ct);

    public Task<TenantStorageLimit?> GetForUpdateAsync(Guid tenantId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Locked quota reads require an open transaction.");

        return db
            .StorageLimits.FromSql(
                $"SELECT * FROM [TenantStorageLimits] WITH (UPDLOCK, HOLDLOCK) WHERE [TenantId] = {tenantId}"
            )
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(ct);
    }
}

public sealed class StoragePolicyRepository(CloudStorageDbContext db) : IStoragePolicyRepository
{
    public void Add(TenantStoragePolicy policy) => db.StoragePolicies.Add(policy);

    public Task<TenantStoragePolicy?> GetAsync(Guid tenantId, CancellationToken ct) =>
        db.StoragePolicies.IgnoreQueryFilters().SingleOrDefaultAsync(policy => policy.TenantId == tenantId, ct);

    public async Task<IReadOnlyList<string>> ListConnectedProviderIdsAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .CloudConnections.IgnoreQueryFilters()
            // Solo las que guardan credencial (Active, Suspended o Paused): una revocada hay que volver a conectarla.
            .Where(connection =>
                connection.TenantId == tenantId
                && (
                    connection.State == CloudConnectionState.Active
                    || connection.State == CloudConnectionState.Suspended
                    || connection.State == CloudConnectionState.Paused
                )
            )
            .Select(connection => connection.Provider)
            .Distinct()
            .ToListAsync(ct);
}

public sealed class TenantCloudConnectionRepository(CloudStorageDbContext db) : ITenantCloudConnectionRepository
{
    public async Task<IReadOnlyList<TenantCloudConnection>> ListByTenantAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .CloudConnections.IgnoreQueryFilters()
            .Where(connection => connection.TenantId == tenantId)
            .ToListAsync(ct);

    public async Task<int> DiscardOAuthStatesInitiatedByAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var states = await db
            .CloudProviderOAuthStates.IgnoreQueryFilters()
            .Where(state => state.TenantId == tenantId && state.InitiatedByUserId == userId)
            .ToListAsync(ct);
        db.CloudProviderOAuthStates.RemoveRange(states);
        return states.Count;
    }

    public Task<TenantExternalDriveAccess?> GetExternalDriveAccessAsync(Guid tenantId, CancellationToken ct) =>
        db.ExternalDriveAccesses.IgnoreQueryFilters().SingleOrDefaultAsync(access => access.TenantId == tenantId, ct);

    public void AddExternalDriveAccess(TenantExternalDriveAccess access) => db.ExternalDriveAccesses.Add(access);

    public void AddAudit(CloudConnectionAuditEntry entry) => db.CloudConnectionAuditEntries.Add(entry);

    public async Task<IReadOnlyList<Guid>> ListTenantsDueForSweepAsync(DateTime nowUtc, CancellationToken ct)
    {
        var warnFrom = nowUtc + TenantCloudConnection.GraceWarningLead;
        return await db
            .CloudConnections.IgnoreQueryFilters()
            .Where(connection =>
                connection.State == CloudConnectionState.Suspended && connection.GraceEndsAtUtc <= warnFrom
                || connection.AdminNoticePending
                // D-93: OneDrive con el permiso de antes, sin avisar todavía (refleja RequiresReconnect).
                || connection.Provider == CloudProviderIds.OneDrive
                    && connection.GrantedScopes == null
                    && connection.ReconnectNoticeSentAtUtc == null
                    && connection.State != CloudConnectionState.Revoked
                    && connection.State != CloudConnectionState.Disconnected
            )
            .Select(connection => connection.TenantId)
            .Distinct()
            .ToListAsync(ct);
    }
}

/// <summary>Fase C3 — links de compartir. GetByTokenHashAsync siempre trae los Recipients: la resolucion de acceso los necesita.</summary>
public sealed class ShareLinkRepository(CloudStorageDbContext db) : IShareLinkRepository
{
    public void Add(ShareLink link) => db.ShareLinks.Add(link);

    public Task<ShareLink?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        db.ShareLinks.IgnoreQueryFilters().SingleOrDefaultAsync(link => link.TenantId == tenantId && link.Id == id, ct);

    // RBAC Fase 5 — resolución pública del token (PublicShareController), sin tenant en contexto
    // por diseño (el token en sí es la autorización); IgnoreQueryFilters() explícito.
    public Task<ShareLink?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct) =>
        db
            .ShareLinks.IgnoreQueryFilters()
            .Include(link => link.Recipients)
            .SingleOrDefaultAsync(link => link.TokenHash == tokenHash, ct);

    // Tracked (sin AsNoTracking): el consumer de offboard los revoca y persiste. IgnoreQueryFilters
    // porque corre system-level (sin tenant en contexto); el WHERE acota por TenantId explícito.
    public async Task<IReadOnlyList<ShareLink>> ListActiveByCreatorAsync(
        Guid tenantId,
        Guid createdByUserId,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .Where(link =>
                link.TenantId == tenantId
                && link.CreatedByUserId == createdByUserId
                && link.Status == ShareStatus.Active
            )
            .ToListAsync(ct);

    // Tracked y con Recipients: el consumer de offboard saca al retirado de los destinatarios.
    public async Task<IReadOnlyList<ShareLink>> ListActiveWithUserRecipientAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .Include(link => link.Recipients)
            .Where(link =>
                link.TenantId == tenantId
                && link.Status == ShareStatus.Active
                && link.Recipients.Any(r => r.Kind == ShareRecipientKind.User && r.RecipientUserId == userId)
            )
            .ToListAsync(ct);

    // Mismo filtro que ListActiveByCreatorAsync (activos del creador), solo cuenta — pre-flight de impacto.
    public Task<int> CountActiveByCreatorAsync(Guid tenantId, Guid createdByUserId, CancellationToken ct) =>
        db
            .ShareLinks.IgnoreQueryFilters()
            .CountAsync(
                link =>
                    link.TenantId == tenantId
                    && link.CreatedByUserId == createdByUserId
                    && link.Status == ShareStatus.Active,
                ct
            );

    public async Task<IReadOnlyList<ShareLink>> ListForResourceAsync(
        Guid tenantId,
        Guid resourceId,
        ShareResourceType resourceType,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(link =>
                link.TenantId == tenantId && link.ResourceId == resourceId && link.ResourceType == resourceType
            )
            .OrderByDescending(link => link.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ShareLink>> ListSharedWithUserAsync(
        Guid tenantId,
        Guid userId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(link =>
                link.TenantId == tenantId
                && link.Status == ShareStatus.Active
                && (
                    link.Visibility == ShareVisibility.TenantOnly
                    || (
                        link.Visibility == ShareVisibility.SpecificUsers
                        && link.Recipients.Any(r => r.Kind == ShareRecipientKind.User && r.RecipientUserId == userId)
                    )
                )
            )
            .OrderByDescending(link => link.CreatedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ShareLink>> ListSharedWithCustomerAsync(
        Guid tenantId,
        Guid customerId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(link =>
                link.TenantId == tenantId
                && link.Status == ShareStatus.Active
                && link.Visibility == ShareVisibility.TenantCustomers
                && (
                    !link.Recipients.Any()
                    || link.Recipients.Any(r =>
                        r.Kind == ShareRecipientKind.Customer && r.RecipientCustomerId == customerId
                    )
                )
            )
            .OrderByDescending(link => link.CreatedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ShareLink>> ListActivePublicFolderSharesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(link =>
                link.TenantId == tenantId
                && link.Status == ShareStatus.Active
                && link.ResourceType == ShareResourceType.Folder
                && link.Visibility == ShareVisibility.Public
                && folderIds.Contains(link.ResourceId)
            )
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListResourceIdsWithActiveShareAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> resourceIds,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        await db
            .ShareLinks.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(link =>
                link.TenantId == tenantId
                && resourceIds.Contains(link.ResourceId)
                && link.Status == ShareStatus.Active
                && link.ExpiresAtUtc > nowUtc
                && (link.MaxAccessCount == null || link.AccessCount < link.MaxAccessCount)
            )
            .Select(link => link.ResourceId)
            .Distinct()
            .ToListAsync(ct);
}

public sealed class StorageAuditRepository(CloudStorageDbContext db) : IStorageAuditRepository
{
    public void Add(StorageAccessLog log) => db.AccessLogs.Add(log);

    public async Task<IReadOnlyList<StorageAccessLog>> ListAsync(
        Guid tenantId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .AccessLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => log.TenantId == tenantId)
            .OrderByDescending(log => log.OccurredAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct) =>
        db
            .AccessLogs.IgnoreQueryFilters()
            .Where(log => log.OccurredAtUtc < cutoffUtc)
            .Take(batchSize)
            .ExecuteDeleteAsync(ct);
}

/// <summary>Fase L1.3 — expedientes DMCA (ver Domain/Legal/DmcaNotice.cs).</summary>
public sealed class DmcaNoticeRepository(CloudStorageDbContext db) : IDmcaNoticeRepository
{
    private static readonly DmcaNoticeStatus[] ActiveStatuses =
    [
        DmcaNoticeStatus.Received,
        DmcaNoticeStatus.CounterNoticeSubmitted,
    ];

    public void Add(DmcaNotice notice) => db.DmcaNotices.Add(notice);

    public Task<DmcaNotice?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        db
            .DmcaNotices.IgnoreQueryFilters()
            .SingleOrDefaultAsync(notice => notice.TenantId == tenantId && notice.Id == id, ct);

    public Task<bool> HasActiveNoticeForFileAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        db
            .DmcaNotices.IgnoreQueryFilters()
            .AnyAsync(
                notice =>
                    notice.TenantId == tenantId && notice.FileId == fileId && ActiveStatuses.Contains(notice.Status),
                ct
            );
}
