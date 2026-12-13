using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Platform;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Transports.Sending;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Fakes compartidos por los tests de comandos de aplicacion (papelera Fase C1, carpetas Fase C2).</summary>
internal sealed class FakeFileObjectRepository : IFileObjectRepository
{
    private readonly Dictionary<Guid, FileObject> _byId = [];

    public void Seed(FileObject file) => _byId[file.Id] = file;

    public IReadOnlyCollection<FileObject> All() => _byId.Values.ToList();

    public bool Removed(Guid fileId) => !_byId.ContainsKey(fileId);

    public void Add(FileObject file) => _byId[file.Id] = file;

    public void Remove(FileObject file) => _byId.Remove(file.Id);

    public Task<FileObject?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        Task.FromResult(_byId.TryGetValue(fileId, out var file) && file.TenantId == tenantId ? file : null);

    public Task<IReadOnlyList<QuotaFootprintInput>> ListQuotaInputsAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<QuotaFootprintInput>>(
            _byId
                .Values.Where(file => file.TenantId == tenantId)
                .Select(file => new QuotaFootprintInput(
                    file.Status,
                    file.StatusBeforeSoftDelete,
                    file.ScanReport,
                    file.SizeBytes
                ))
                .ToList()
        );

    public int LockedReads { get; private set; }

    public Task<FileObject?> GetForUpdateAsync(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        LockedReads++;
        return GetAsync(tenantId, fileId, ct);
    }

    public Task<IReadOnlyList<FileObject>> ListAsync(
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
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file =>
                    file.TenantId == tenantId
                    && file.Status != FileStatus.SoftDeleted
                    && (
                        folderType == null
                            ? file.FolderType != FolderType.Avatars && file.FolderType != FolderType.RecordingTracks
                            : file.FolderType == folderType
                    )
                    && (
                        restrictedCustomerId == null
                        || (file.OwnerType == OwnerType.Customer && file.OwnerId == restrictedCustomerId)
                    )
                    && (restrictedCustomerId != null || ownerType == null || file.OwnerType == ownerType)
                    && (restrictedCustomerId != null || ownerId == null || file.OwnerId == ownerId)
                    && (
                        restrictedCustomerId != null
                        || assignedCustomerIds == null
                        || file.OwnerType != OwnerType.Customer
                        || (file.OwnerId.HasValue && assignedCustomerIds.Contains(file.OwnerId.Value))
                    )
                )
                .OrderByDescending(file => file.CreatedAtUtc)
                .Skip(skip)
                .Take(take)
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListExpiredUploadsAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FileObject>>([]);

    public Task<IReadOnlyList<FileObject>> ListStuckScansAsync(DateTime olderThanUtc, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file =>
                    file.Status is FileStatus.PendingScan or FileStatus.Scanning
                    && (file.ScanQueuedAtUtc ?? file.CreatedAtUtc) <= olderThanUtc
                )
                .OrderBy(file => file.ScanQueuedAtUtc ?? file.CreatedAtUtc)
                .Take(take)
                .ToList()
        );

    // Las pruebas del job usan el repositorio real en memoria.
    public Task<IReadOnlyList<UndeclaredSourceFile>> ListUndeclaredSourceFilesAsync(
        UndeclaredSourceFile? after,
        int take,
        CancellationToken ct
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> DistinctTenantsWithUnfiledFilesAsync(
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Guid>>(
            _byId
                .Values.Where(f =>
                    f.FolderId == null && f.Status != FileStatus.SoftDeleted && navigableTypes.Contains(f.FolderType)
                )
                .Select(f => f.TenantId)
                .Distinct()
                .ToList()
        );

    public Task<IReadOnlyList<UnfiledFileGroup>> SummarizeUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<UnfiledFileGroup>>(
            _byId
                .Values.Where(f =>
                    f.TenantId == tenantId
                    && f.FolderId == null
                    && f.Status != FileStatus.SoftDeleted
                    && navigableTypes.Contains(f.FolderType)
                )
                .GroupBy(f => (f.OwnerType, f.OwnerId, f.FolderType))
                .Select(g => new UnfiledFileGroup(g.Key.OwnerType, g.Key.OwnerId, g.Key.FolderType, g.Count()))
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> NextUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(f =>
                    f.TenantId == tenantId
                    && f.FolderId == null
                    && f.Status != FileStatus.SoftDeleted
                    && navigableTypes.Contains(f.FolderType)
                )
                .OrderBy(f => f.CreatedAtUtc)
                .Take(take)
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListSoftDeletedAsync(
        Guid tenantId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId.Values.Where(file => file.TenantId == tenantId && file.Status == FileStatus.SoftDeleted).ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListPurgeablePastRetentionAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file => file.Status == FileStatus.SoftDeleted && file.SoftDeleteExpiresAtUtc <= nowUtc)
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListSoftDeletedLooseAsync(
        Guid tenantId,
        int skip,
        int take,
        bool excludeOwnerMediated,
        IReadOnlyCollection<Guid> confirmedByOwner,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file =>
                    file.TenantId == tenantId
                    && file.Status == FileStatus.SoftDeleted
                    && file.DeletedBatchId == null
                    && file.FolderType != FolderType.Avatars
                    && file.FolderType != FolderType.RecordingTracks
                )
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListSoftDeletedNoteFilesAsync(
        Guid tenantId,
        int take,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<FileObject>>(DeletedNoteFiles(tenantId).Take(take).ToList());

    public Task<IReadOnlyList<FileObject>> ListSoftDeletedByNoteAsync(
        Guid tenantId,
        Guid noteId,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            DeletedNoteFiles(tenantId).Where(file => file.SourceResourceId == noteId).ToList()
        );

    private IEnumerable<FileObject> DeletedNoteFiles(Guid tenantId) =>
        _byId.Values.Where(file =>
            file.TenantId == tenantId
            && file.Status == FileStatus.SoftDeleted
            && file.SourceResourceType == FileReadGate.NoteResourceType
        );

    public Task<IReadOnlyList<FileObject>> ListByDeletedBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId.Values.Where(file => file.TenantId == tenantId && file.DeletedBatchId == batchId).ToList()
        );

    public Task<int> CountByDeletedBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct) =>
        Task.FromResult(_byId.Values.Count(file => file.TenantId == tenantId && file.DeletedBatchId == batchId));

    private IEnumerable<FileObject> FilesInFolder(
        Guid tenantId,
        Guid? folderId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter
    )
    {
        var query = _byId.Values.Where(file =>
            file.TenantId == tenantId
            && file.FolderId == folderId
            && file.Status != FileStatus.SoftDeleted
            && (ownerType == null || file.OwnerType == ownerType)
            && (ownerId == null || file.OwnerId == ownerId)
            && (
                assignedCustomerIds == null
                || file.OwnerType != OwnerType.Customer
                || (file.OwnerId.HasValue && assignedCustomerIds.Contains(file.OwnerId.Value))
            )
        );
        if (filter.FolderTypes is { Count: > 0 } fts)
            query = query.Where(f => fts.Contains(f.FolderType));
        if (filter.TaxYears is { Count: > 0 } yrs)
            query = query.Where(f => f.TaxYear != null && yrs.Contains(f.TaxYear.Value));
        if (filter.Statuses is { Count: > 0 } sts)
            query = query.Where(f => sts.Contains(f.Status));
        if (filter.Extensions is { Count: > 0 } exts)
            query = query.Where(f =>
                exts.Any(e => f.OriginalName.EndsWith("." + e.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            );
        return query;
    }

    private static IEnumerable<FileObject> OrderFiles(IEnumerable<FileObject> files, FolderContentsFilter filter)
    {
        Func<FileObject, IComparable> key = filter.SortKey switch
        {
            FileSortKey.Modified => f => f.ScannedAtUtc ?? f.CreatedAtUtc,
            FileSortKey.Size => f => f.SizeBytes,
            _ => f => f.OriginalName,
        };
        var ordered = filter.SortDescending
            ? files.OrderByDescending(key).ThenByDescending(f => f.Id)
            : files.OrderBy(key).ThenBy(f => f.Id);
        return ordered;
    }

    public Task<IReadOnlyList<FileObject>> ListInFolderAsync(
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
        var ordered = OrderFiles(
            FilesInFolder(tenantId, folderId, assignedCustomerIds, ownerType, ownerId, filter),
            filter
        );
        if (take is not null)
            ordered = ordered.Skip(skip ?? 0).Take(take.Value);
        return Task.FromResult<IReadOnlyList<FileObject>>(ordered.ToList());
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
    ) => Task.FromResult(FilesInFolder(tenantId, folderId, assignedCustomerIds, ownerType, ownerId, filter).Count());

    public Task<IReadOnlyList<FileObject>> ListInFoldersAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file =>
                    file.TenantId == tenantId
                    && file.FolderId is { } folderId
                    && folderIds.Contains(folderId)
                    && file.Status != FileStatus.SoftDeleted
                    && (
                        assignedCustomerIds == null
                        || file.OwnerType != OwnerType.Customer
                        || (file.OwnerId.HasValue && assignedCustomerIds.Contains(file.OwnerId.Value))
                    )
                )
                .ToList()
        );

    public Task<IReadOnlyList<FileObject>> ListInFoldersForUpdateAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(file =>
                    file.TenantId == tenantId
                    && file.FolderId is { } folderId
                    && folderIds.Contains(folderId)
                    && file.Status != FileStatus.SoftDeleted
                )
                .ToList()
        );

    public Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            _byId
                .Values.Where(f => f.TenantId == tenantId && ids.Contains(f.Id))
                .ToDictionary(f => f.Id, f => f.OriginalName)
        );

    public Task<IReadOnlyList<FileObject>> ListLiveByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<FileObject>>(
            _byId
                .Values.Where(f => f.TenantId == tenantId && ids.Contains(f.Id) && f.Status != FileStatus.SoftDeleted)
                .ToList()
        );
}

internal sealed class FakeFolderRepository : IFolderRepository
{
    private readonly Dictionary<Guid, Folder> _byId = [];

    public void Seed(Folder folder) => _byId[folder.Id] = folder;

    /// <summary>
    /// Simula que la fila de un Add() nunca llega a persistirse (la transaccion del
    /// "perdedor" de una carrera hace rollback en SaveChangesAsync) — sin esto, un test de
    /// race condition dejaria dos filas visibles para el mismo (dueno, categoria) en el
    /// diccionario del fake, cosa que jamas pasaria contra SQL Server real (una query
    /// posterior a un SaveChanges fallido no ve filas de una transaccion que no comiteo).
    /// </summary>
    public bool SimulateAddNeverPersists { get; set; }

    public void Add(Folder folder)
    {
        if (!SimulateAddNeverPersists)
            _byId[folder.Id] = folder;
    }

    public void Remove(Folder folder) => _byId.Remove(folder.Id);

    public Task<Folder?> GetAsync(Guid tenantId, Guid folderId, CancellationToken ct) =>
        Task.FromResult(_byId.TryGetValue(folderId, out var folder) && folder.TenantId == tenantId ? folder : null);

    public List<Guid> LockedReads { get; } = [];

    public Task<Folder?> GetForUpdateAsync(Guid tenantId, Guid folderId, CancellationToken ct)
    {
        LockedReads.Add(folderId);
        return GetAsync(tenantId, folderId, ct);
    }

    public Task<Folder?> GetByNameUnderParentAsync(
        Guid tenantId,
        Guid? parentFolderId,
        string name,
        OwnerType ownerType,
        Guid? ownerId,
        CancellationToken ct
    ) =>
        Task.FromResult(
            _byId.Values.FirstOrDefault(f =>
                f.TenantId == tenantId
                && f.ParentFolderId == parentFolderId
                && f.Name == name
                && f.OwnerType == ownerType
                && f.OwnerId == ownerId
            )
        );

    private IEnumerable<Folder> Subfolders(
        Guid tenantId,
        Guid? parentFolderId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId
    ) =>
        _byId.Values.Where(f =>
            f.TenantId == tenantId
            && f.ParentFolderId == parentFolderId
            && !f.IsDeleted
            && (ownerType == null || f.OwnerType == ownerType)
            && (ownerId == null || f.OwnerId == ownerId)
            && (
                assignedCustomerIds == null
                || f.OwnerType != OwnerType.Customer
                || (f.OwnerId.HasValue && assignedCustomerIds.Contains(f.OwnerId.Value))
            )
        );

    public Task<IReadOnlyList<Folder>> ListSubfoldersAsync(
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
        var folders = Subfolders(tenantId, parentFolderId, assignedCustomerIds, ownerType, ownerId);
        Func<Folder, IComparable> key = filter.SortKey == FileSortKey.Modified ? f => f.CreatedAtUtc : f => f.Name;
        var ordered = (
            filter.SortDescending
                ? folders.OrderByDescending(key).ThenByDescending(f => f.Id)
                : folders.OrderBy(key).ThenBy(f => f.Id)
        ).AsEnumerable();
        if (take is not null)
            ordered = ordered.Skip(skip ?? 0).Take(take.Value);
        return Task.FromResult<IReadOnlyList<Folder>>(ordered.ToList());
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
    ) => Task.FromResult(Subfolders(tenantId, parentFolderId, assignedCustomerIds, ownerType, ownerId).Count());

    public Task<IReadOnlyList<Folder>> ListByPathPrefixAsync(
        Guid tenantId,
        string relativePathPrefix,
        CancellationToken ct
    )
    {
        var prefix = relativePathPrefix + "/";
        return Task.FromResult<IReadOnlyList<Folder>>(
            _byId
                .Values.Where(f => f.TenantId == tenantId && !f.IsDeleted && f.RelativePath.StartsWith(prefix))
                .ToList()
        );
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
        Task.FromResult(
            _byId.Values.Any(f =>
                f.TenantId == tenantId
                && f.ParentFolderId == parentFolderId
                && f.Name == name
                && f.OwnerType == ownerType
                && f.OwnerId == ownerId
                && f.Id != (excludeFolderId ?? Guid.Empty)
            )
        );

    public Task<Folder?> GetByOwnerAndCategoryAsync(
        Guid tenantId,
        OwnerType ownerType,
        Guid? ownerId,
        string category,
        CancellationToken ct
    ) =>
        Task.FromResult(
            _byId.Values.FirstOrDefault(f =>
                f.TenantId == tenantId && f.OwnerType == ownerType && f.OwnerId == ownerId && f.Category == category
            )
        );

    public Task<IReadOnlyList<Folder>> ListAllForOwnerScopeAsync(
        Guid tenantId,
        OwnerType? ownerType,
        Guid? ownerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Folder>>(
            _byId
                .Values.Where(f =>
                    f.TenantId == tenantId
                    && !f.IsDeleted
                    && (ownerType == null || f.OwnerType == ownerType)
                    && (ownerId == null || f.OwnerId == ownerId)
                    && (
                        assignedCustomerIds == null
                        || f.OwnerType != OwnerType.Customer
                        || (f.OwnerId.HasValue && assignedCustomerIds.Contains(f.OwnerId.Value))
                    )
                )
                .ToList()
        );

    public Task<IReadOnlyList<Folder>> ListSoftDeletedRootsAsync(
        Guid tenantId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Folder>>(
            _byId
                .Values.Where(f => f.TenantId == tenantId && f.IsDeleted && f.DeletedBatchId == f.Id)
                .OrderByDescending(f => f.SoftDeletedAtUtc)
                .Skip(skip)
                .Take(take)
                .ToList()
        );

    public Task<IReadOnlyList<Folder>> ListBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Folder>>(
            _byId.Values.Where(f => f.TenantId == tenantId && f.DeletedBatchId == batchId).ToList()
        );

    public Task<IReadOnlyList<Folder>> ListPurgeableRootsPastRetentionAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Folder>>(
            _byId
                .Values.Where(f => f.IsDeleted && f.DeletedBatchId == f.Id && f.SoftDeleteExpiresAtUtc <= nowUtc)
                .Take(take)
                .ToList()
        );

    public Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            _byId.Values.Where(f => f.TenantId == tenantId && ids.Contains(f.Id)).ToDictionary(f => f.Id, f => f.Name)
        );
}

internal sealed class FakeStorageLimitRepository : IStorageLimitRepository
{
    private readonly Dictionary<Guid, TenantStorageLimit> _byTenant = [];

    public void Seed(TenantStorageLimit limit) => _byTenant[limit.TenantId] = limit;

    public void Add(TenantStorageLimit limit) => _byTenant[limit.TenantId] = limit;

    public Task<TenantStorageLimit?> GetAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(_byTenant.GetValueOrDefault(tenantId));

    public Task<TenantStorageLimit?> GetForUpdateAsync(Guid tenantId, CancellationToken ct) => GetAsync(tenantId, ct);
}

internal sealed class FakeStorageReservationRepository
    : TaxVision.CloudStorage.Application.Quotas.IStorageReservationRepository
{
    public List<StorageReservation> Reservations { get; } = [];
    public long HeldReservedBytes { get; set; }

    public void Add(StorageReservation reservation) => Reservations.Add(reservation);

    public Task<StorageReservation?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        Task.FromResult(Reservations.SingleOrDefault(r => r.TenantId == tenantId && r.Id == id));

    public Task<long> SumReservedAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(Reservations.Where(r => r.TenantId == tenantId).Sum(r => r.RemainingBytes) + HeldReservedBytes);

    public Task<IReadOnlyList<TaxVision.CloudStorage.Application.Quotas.StorageReservationRef>> ListExpiredAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) => throw new NotSupportedException("Se prueba contra la base real.");
}

internal sealed class FakeHeldFileRepository : TaxVision.CloudStorage.Application.Quotas.IHeldFileRepository
{
    public List<HeldFile> Held { get; } = [];

    public void Add(HeldFile held) => Held.Add(held);

    public void Remove(HeldFile held) => Held.Remove(held);

    public Task<HeldFile?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        Task.FromResult(Held.SingleOrDefault(h => h.TenantId == tenantId && h.Id == fileId));

    public Task<long> SumRecordingBytesAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(
            Held.Where(h => h.TenantId == tenantId && HeldFilePolicy.IsRecording(h.FolderType)).Sum(h => h.SizeBytes)
        );

    public Task<IReadOnlyList<TaxVision.CloudStorage.Application.Quotas.HeldFileRef>> ListReleasableAsync(
        int take,
        CancellationToken ct
    ) => throw new NotSupportedException("Se prueba contra la base real.");

    public Task<IReadOnlyList<TaxVision.CloudStorage.Application.Quotas.HeldFileRef>> ListExpiredAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct
    ) => throw new NotSupportedException("Se prueba contra la base real.");

    public Task<IReadOnlyList<Guid>> ListTenantsWithAlertsAsync(DateTime nowUtc, CancellationToken ct) =>
        throw new NotSupportedException("Se prueba contra la base real.");

    public Task<TaxVision.CloudStorage.Application.Quotas.HeldFilesSummary> SummarizeAsync(
        Guid tenantId,
        CancellationToken ct
    )
    {
        var mine = Held.Where(h => h.TenantId == tenantId).ToList();
        var recordings = mine.Count(h => HeldFilePolicy.IsRecording(h.FolderType));
        var signatures = mine.Count(h =>
            !HeldFilePolicy.IsRecording(h.FolderType) && h.RequestingService == HeldFilePolicy.Signature
        );
        return Task.FromResult(
            new TaxVision.CloudStorage.Application.Quotas.HeldFilesSummary(
                signatures,
                mine.Count - recordings - signatures,
                recordings,
                mine.Sum(h => h.SizeBytes),
                mine.Count == 0 ? null : mine.Min(h => h.HeldAtUtc)
            )
        );
    }

    public Task<IReadOnlyList<HeldFile>> ListUnannouncedAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HeldFile>>([
            .. Held.Where(h => h.TenantId == tenantId && h.NotifiedAtUtc is null),
        ]);

    public Task<IReadOnlyList<HeldFile>> ListExpiringAsync(Guid tenantId, DateTime untilUtc, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HeldFile>>([
            .. Held.Where(h => h.TenantId == tenantId && h.ExpiresAtUtc <= untilUtc && h.ExpiryNotifiedAtUtc is null),
        ]);

    public TaxVision.CloudStorage.Application.Quotas.HeldFileKeeper Keeper(
        FakeObjectStorage? storage = null,
        IStoragePlatformSettingsProvider? platform = null,
        ISystemClock? clock = null
    ) =>
        new(
            this,
            storage ?? new FakeObjectStorage(),
            Microsoft.Extensions.Options.Options.Create(
                new TaxVision.CloudStorage.Application.Configuration.CloudStorageOptions()
            ),
            platform ?? new FakeStoragePlatformSettingsProvider(),
            clock ?? new FakeSystemClock(DateTime.UtcNow)
        );
}

/// <summary>Fase C3 — resuelve por hash igual que la implementacion real (byte[] no tiene equality estructural, se compara con SequenceEqual).</summary>
internal sealed class FakeShareLinkRepository : IShareLinkRepository
{
    private readonly Dictionary<Guid, ShareLink> _byId = [];

    public void Seed(ShareLink link) => _byId[link.Id] = link;

    public void Add(ShareLink link) => _byId[link.Id] = link;

    public Task<ShareLink?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        Task.FromResult(_byId.TryGetValue(id, out var link) && link.TenantId == tenantId ? link : null);

    public Task<ShareLink?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct) =>
        Task.FromResult(_byId.Values.FirstOrDefault(link => link.TokenHash.SequenceEqual(tokenHash)));

    public Task<IReadOnlyList<ShareLink>> ListForResourceAsync(
        Guid tenantId,
        Guid resourceId,
        ShareResourceType resourceType,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId && link.ResourceId == resourceId && link.ResourceType == resourceType
                )
                .ToList()
        );

    public Task<IReadOnlyList<ShareLink>> ListActiveByCreatorAsync(
        Guid tenantId,
        Guid createdByUserId,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId
                    && link.CreatedByUserId == createdByUserId
                    && link.Status == ShareStatus.Active
                )
                .ToList()
        );

    public Task<IReadOnlyList<ShareLink>> ListActiveWithUserRecipientAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId && link.Status == ShareStatus.Active && link.HasUserRecipient(userId)
                )
                .ToList()
        );

    public Task<int> CountActiveByCreatorAsync(Guid tenantId, Guid createdByUserId, CancellationToken ct) =>
        Task.FromResult(
            _byId.Values.Count(link =>
                link.TenantId == tenantId
                && link.CreatedByUserId == createdByUserId
                && link.Status == ShareStatus.Active
            )
        );

    public Task<IReadOnlyList<ShareLink>> ListSharedWithUserAsync(
        Guid tenantId,
        Guid userId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId
                    && link.Status == ShareStatus.Active
                    && (link.Visibility == ShareVisibility.TenantOnly || link.HasUserRecipient(userId))
                )
                .ToList()
        );

    public Task<IReadOnlyList<ShareLink>> ListSharedWithCustomerAsync(
        Guid tenantId,
        Guid customerId,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId
                    && link.Status == ShareStatus.Active
                    && link.Visibility == ShareVisibility.TenantCustomers
                    && (!link.HasAnyRecipient || link.HasCustomerRecipient(customerId))
                )
                .ToList()
        );

    public Task<IReadOnlyList<ShareLink>> ListActivePublicFolderSharesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ShareLink>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId
                    && link.Status == ShareStatus.Active
                    && link.ResourceType == ShareResourceType.Folder
                    && link.Visibility == ShareVisibility.Public
                    && folderIds.Contains(link.ResourceId)
                )
                .ToList()
        );

    public Task<IReadOnlyList<Guid>> ListResourceIdsWithActiveShareAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> resourceIds,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<Guid>>(
            _byId
                .Values.Where(link =>
                    link.TenantId == tenantId
                    && resourceIds.Contains(link.ResourceId)
                    && link.Status == ShareStatus.Active
                    && link.ExpiresAtUtc > nowUtc
                    && (link.MaxAccessCount == null || link.AccessCount < link.MaxAccessCount)
                )
                .Select(link => link.ResourceId)
                .Distinct()
                .ToList()
        );
}

/// <summary>Fase C3 — hash reversible trivial (no PBKDF2) para que los tests no paguen el costo de derivacion real.</summary>
internal sealed class FakeShareLinkPasswordHasher : IShareLinkPasswordHasher
{
    public string Hash(string password) => $"hashed:{password}";

    public bool Verify(string password, string hash) => hash == $"hashed:{password}";
}

internal sealed class FakeStorageAuditRepository : IStorageAuditRepository
{
    public List<StorageAccessLog> Logs { get; } = [];

    public void Add(StorageAccessLog log) => Logs.Add(log);

    public Task<IReadOnlyList<StorageAccessLog>> ListAsync(Guid tenantId, int skip, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StorageAccessLog>>(Logs);

    public Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct) =>
        Task.FromResult(Logs.RemoveAll(log => log.OccurredAtUtc < cutoffUtc));
}

internal sealed class FakeDmcaNoticeRepository : IDmcaNoticeRepository
{
    private readonly Dictionary<Guid, DmcaNotice> _byId = [];

    public void Seed(DmcaNotice notice) => _byId[notice.Id] = notice;

    public void Add(DmcaNotice notice) => _byId[notice.Id] = notice;

    public Task<DmcaNotice?> GetAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        Task.FromResult(_byId.TryGetValue(id, out var notice) && notice.TenantId == tenantId ? notice : null);

    public Task<bool> HasActiveNoticeForFileAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        Task.FromResult(
            _byId.Values.Any(notice =>
                notice.TenantId == tenantId
                && notice.FileId == fileId
                && notice.Status is DmcaNoticeStatus.Received or DmcaNoticeStatus.CounterNoticeSubmitted
            )
        );
}

internal sealed class FakeObjectStorage : IObjectStorage
{
    public List<(string Bucket, string ObjectKey)> Deleted { get; } = [];
    public byte[] DownloadContent { get; set; } = [];

    public Task<PresignedUpload> CreateUploadPolicyAsync(
        string bucket,
        string objectKey,
        string contentType,
        long exactSizeBytes,
        TimeSpan lifetime,
        CancellationToken ct
    ) =>
        Task.FromResult(
            new PresignedUpload(
                new Uri($"https://minio.local/{bucket}"),
                new Dictionary<string, string> { ["key"] = objectKey, ["Content-Type"] = contentType }
            )
        );

    public Task<Uri> PresignGetAsync(string bucket, string objectKey, TimeSpan lifetime, CancellationToken ct) =>
        Task.FromResult(new Uri($"https://minio.local/{bucket}/{objectKey}"));

    public List<(string Bucket, string ObjectKey, string ContentDisposition)> PresignedWithDisposition { get; } = [];

    public Task<Uri> PresignGetAsync(
        string bucket,
        string objectKey,
        TimeSpan lifetime,
        string contentDisposition,
        CancellationToken ct
    )
    {
        PresignedWithDisposition.Add((bucket, objectKey, contentDisposition));
        return Task.FromResult(
            new Uri($"https://minio.local/{bucket}/{objectKey}?disposition={Uri.EscapeDataString(contentDisposition)}")
        );
    }

    /// <summary>Null (el default) = comportamiento previo, revienta si algun test la llama sin haberla seteado antes.</summary>
    public long? SizeToReturn { get; set; }

    /// <summary>Tamaño por objeto; gana sobre <see cref="SizeToReturn"/>.</summary>
    public Dictionary<(string Bucket, string ObjectKey), long> ObjectSizes { get; } = [];

    public Task<long> GetSizeAsync(string bucket, string objectKey, CancellationToken ct) =>
        ObjectSizes.TryGetValue((bucket, objectKey), out var known) ? Task.FromResult(known)
        : SizeToReturn is { } size ? Task.FromResult(size)
        : throw new NotImplementedException();

    /// <summary>Seedable para probar el guard de idempotencia de SaveFileFromSourceHandler (destino ya copiado en un intento anterior).</summary>
    public HashSet<(string Bucket, string ObjectKey)> Existing { get; } = [];

    public Task<bool> ExistsAsync(string bucket, string objectKey, CancellationToken ct) =>
        Task.FromResult(
            Existing.Contains((bucket, objectKey))
                || Copied.Any(c => c.DestinationBucket == bucket && c.DestinationObjectKey == objectKey)
        );

    public async Task DownloadAsync(string bucket, string objectKey, Stream destination, CancellationToken ct)
    {
        Downloads.Add((bucket, objectKey));
        if (ThrowOnDownload)
            throw new InvalidOperationException("Simulated missing object.");
        await destination.WriteAsync(DownloadContent, ct);
    }

    /// <summary>Copias y borrados en orden ("copy:origen->destino", "delete:bucket").</summary>
    public List<string> Operations { get; } = [];

    public Task CopyAsync(string sourceBucket, string objectKey, string destinationBucket, CancellationToken ct)
    {
        Copied.Add((sourceBucket, objectKey, destinationBucket, objectKey));
        Operations.Add($"copy:{sourceBucket}->{destinationBucket}");
        return Task.CompletedTask;
    }

    public List<(
        string SourceBucket,
        string SourceObjectKey,
        string DestinationBucket,
        string DestinationObjectKey
    )> Copied { get; } = [];

    public Task CopyAsync(
        string sourceBucket,
        string sourceObjectKey,
        string destinationBucket,
        string destinationObjectKey,
        CancellationToken ct
    )
    {
        Copied.Add((sourceBucket, sourceObjectKey, destinationBucket, destinationObjectKey));
        Operations.Add($"copy:{sourceBucket}->{destinationBucket}");
        return Task.CompletedTask;
    }

    public bool ThrowOnDelete { get; set; }

    public Task DeleteAsync(string bucket, string objectKey, CancellationToken ct)
    {
        if (ThrowOnDelete)
            throw new InvalidOperationException("Simulated storage outage.");
        Deleted.Add((bucket, objectKey));
        Operations.Add($"delete:{bucket}");
        return Task.CompletedTask;
    }

    public List<(string Bucket, string ObjectKey, IReadOnlyDictionary<string, string> Tags)> Tagged { get; } = [];

    public Task SetObjectTagsAsync(
        string bucket,
        string objectKey,
        IReadOnlyDictionary<string, string> tags,
        CancellationToken ct
    )
    {
        Tagged.Add((bucket, objectKey, tags));
        return Task.CompletedTask;
    }

    public List<(string Bucket, string ObjectKey)> DeletedAllVersions { get; } = [];

    public Task DeleteAllVersionsAsync(string bucket, string objectKey, CancellationToken ct)
    {
        DeletedAllVersions.Add((bucket, objectKey));
        return Task.CompletedTask;
    }

    /// <summary>Simula un objeto que ya no está en MinIO (purgado) al descargarlo.</summary>
    public bool ThrowOnDownload { get; set; }

    public List<(string Bucket, string ObjectKey)> Downloads { get; } = [];
}

/// <summary>Fase U — fake de IMultipartUploadStorage (AWSSDK.S3 en Infrastructure, no el SDK "Minio").</summary>
internal sealed class FakeMultipartUploadStorage : IMultipartUploadStorage
{
    public List<(string Bucket, string ObjectKey, long TotalSizeBytes, long PartSizeBytes)> Initiated { get; } = [];
    public List<(
        string Bucket,
        string ObjectKey,
        string UploadId,
        IReadOnlyList<MultipartPart> Parts
    )> Completed { get; } = [];
    public List<(string Bucket, string ObjectKey, string UploadId)> Aborted { get; } = [];

    /// <summary>Simula un fallo de ensamblado en el storage (ETags invalidos, parte faltante, etc).</summary>
    public bool ThrowOnComplete { get; set; }

    public Task<MultipartUploadInitiation> InitiateAsync(
        string bucket,
        string objectKey,
        string contentType,
        long totalSizeBytes,
        long partSizeBytes,
        TimeSpan urlLifetime,
        CancellationToken ct
    )
    {
        Initiated.Add((bucket, objectKey, totalSizeBytes, partSizeBytes));
        var uploadId = $"upload-{Guid.NewGuid():N}";
        var partCount = (int)Math.Ceiling((double)totalSizeBytes / partSizeBytes);
        var parts = Enumerable
            .Range(1, partCount)
            .Select(n => new MultipartPartUploadUrl(n, new Uri($"https://minio.local/{bucket}/{objectKey}?part={n}")))
            .ToArray();
        return Task.FromResult(new MultipartUploadInitiation(uploadId, parts));
    }

    public Task CompleteAsync(
        string bucket,
        string objectKey,
        string uploadId,
        IReadOnlyList<MultipartPart> parts,
        CancellationToken ct
    )
    {
        if (ThrowOnComplete)
            throw new InvalidOperationException("Simulated multipart complete failure.");
        Completed.Add((bucket, objectKey, uploadId, parts));
        return Task.CompletedTask;
    }

    public Task AbortAsync(string bucket, string objectKey, string uploadId, CancellationToken ct)
    {
        Aborted.Add((bucket, objectKey, uploadId));
        return Task.CompletedTask;
    }
}

internal sealed class FakeSystemClock(DateTime utcNow) : ISystemClock
{
    public DateTime UtcNow { get; } = utcNow;
}

/// <summary>Resolver con la regla real y el catálogo sembrado, sin BD; <see cref="MaxFileSizeOverride"/> simula una fila de tamaño.</summary>
internal sealed class FakeUploadPolicyResolver : TaxVision.CloudStorage.Application.Quotas.IUploadPolicyResolver
{
    /// <summary>Simula una fila administrada: reemplaza solo el tamaño, nunca los tipos.</summary>
    public long? MaxFileSizeOverride { get; set; }

    public Task<TaxVision.CloudStorage.Domain.FileTypes.EffectiveUploadPolicy> ResolveAsync(
        Guid tenantId,
        TaxVision.CloudStorage.Domain.Quotas.TenantStorageLimit limit,
        FolderType folderType,
        bool forCustomerPortal,
        CancellationToken ct
    ) =>
        Task.FromResult(
            TaxVision.CloudStorage.Domain.FileTypes.EffectiveUploadPolicyCalculator.Calculate(
                TestFilePolicyCatalog.Folder(folderType),
                TestFilePolicyCatalog.FileTypes(),
                limit.PlanAllowance(),
                MaxFileSizeOverride,
                forCustomerPortal ? limit.PortalRestriction() : null
            )
        );
}

internal sealed class FakeUnitOfWork : BuildingBlocks.Persistence.IUnitOfWork
{
    public int SaveChangesCallCount { get; private set; }

    /// <summary>
    /// Simula el ConflictException real que CloudStorageDbContext.SaveChangesAsync lanza
    /// ante una violacion de indice unico (ej. IX_Folders_Owner_Category en una carrera
    /// real) — se resetea despues de dispararse una vez, igual que en producción una
    /// segunda llamada (la del handler buscando al ganador) no vuelve a chocar.
    /// </summary>
    public bool ThrowConflictOnNextSave { get; set; }

    /// <summary>Simula que el guardado falla cuando se cumple la condición (p. ej. el último SaveChanges).</summary>
    public Func<bool>? FailSaveWhen { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCallCount++;
        if (FailSaveWhen?.Invoke() == true)
            throw new InvalidOperationException("Simulated save failure.");
        if (ThrowConflictOnNextSave)
        {
            ThrowConflictOnNextSave = false;
            throw new BuildingBlocks.Results.ConflictException("Persistence.UniqueConstraint", "Simulated race.");
        }
        return Task.FromResult(1);
    }
}

/// <summary>Fake minimo de IMessageBus — solo captura lo publicado via PublishAsync; el resto lanza si se usa.</summary>
/// <summary>Turno de escaneo en memoria: los archivos de <see cref="ScansInProgress"/> ya los tiene otro.</summary>
internal sealed class FakeScanClaims : IScanClaims
{
    public HashSet<Guid> ScansInProgress { get; } = [];

    public Task<IAsyncDisposable?> TryClaimAsync(Guid fileId, CancellationToken ct) =>
        Task.FromResult<IAsyncDisposable?>(ScansInProgress.Contains(fileId) ? null : new Claim());

    private sealed class Claim : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeMessageBus : IMessageBus
{
    public List<object> Published { get; } = [];

    /// <summary>Atiende <c>InvokeAsync</c> (p. ej. con el handler real del mensaje); sin esto, revienta.</summary>
    public Func<object, Task>? OnInvoke { get; set; }

    /// <summary>Atiende <c>InvokeAsync&lt;T&gt;</c> devolviendo la respuesta; sin esto, revienta.</summary>
    public Func<object, Task<object?>>? OnInvokeWithResult { get; set; }

    /// <summary>Se llama al publicar (p. ej. para comprobar que ya se guardó).</summary>
    public Action<object>? OnPublish { get; init; }

    public ValueTask PublishAsync<T>(T message, DeliveryOptions? options = null)
    {
        if (message is not null)
        {
            Published.Add(message);
            OnPublish?.Invoke(message);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask SendAsync<T>(T message, DeliveryOptions? options = null) => throw new NotImplementedException();

    public ValueTask BroadcastToTopicAsync(string topicName, object message, DeliveryOptions? options = null) =>
        throw new NotImplementedException();

    public IReadOnlyList<Envelope> PreviewSubscriptions(object message) => throw new NotImplementedException();

    public IReadOnlyList<Envelope> PreviewSubscriptions(object message, DeliveryOptions options) =>
        throw new NotImplementedException();

    public IDestinationEndpoint EndpointFor(string endpointName) => throw new NotImplementedException();

    public IDestinationEndpoint EndpointFor(Uri uri) => throw new NotImplementedException();

    public Task InvokeForTenantAsync(
        string tenantId,
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public Task<T> InvokeForTenantAsync<T>(
        string tenantId,
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public string? TenantId
    {
        get => null;
        set { }
    }

    public Task InvokeAsync(object message, CancellationToken cancellation = default, TimeSpan? timeout = null) =>
        OnInvoke is { } invoke ? invoke(message) : throw new NotImplementedException();

    public Task InvokeAsync(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public async Task<T> InvokeAsync<T>(
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => OnInvokeWithResult is { } invoke ? (T)(await invoke(message))! : throw new NotImplementedException();

    public Task<T> InvokeAsync<T>(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public IAsyncEnumerable<TResponse> StreamAsync<TResponse>(
        object message,
        CancellationToken cancellation = default
    ) => throw new NotImplementedException();

    public IAsyncEnumerable<TResponse> StreamAsync<TResponse>(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default
    ) => throw new NotImplementedException();
}

/// <summary>
/// Ajustes de plataforma fijos para los handlers. Los topes se fijan por reflexión para poder probar bordes
/// por debajo de los rangos que acepta PlatformAdmin (p. ej. un ZIP de 0 archivos).
/// </summary>
internal sealed class FakeStoragePlatformSettingsProvider(StoragePlatformSettings? settings = null)
    : IStoragePlatformSettingsProvider
{
    public StoragePlatformSettings Settings { get; } = settings ?? StoragePlatformSettings.Defaults();

    public int Invalidations { get; private set; }

    public Task<StoragePlatformSettings> GetAsync(CancellationToken ct) => Task.FromResult(Settings);

    public void Invalidate() => Invalidations++;

    public static FakeStoragePlatformSettingsProvider With(params (string Property, object Value)[] overrides)
    {
        var settings = StoragePlatformSettings.Defaults();
        foreach (var (property, value) in overrides)
            typeof(StoragePlatformSettings).GetProperty(property)!.SetValue(settings, value);
        return new FakeStoragePlatformSettingsProvider(settings);
    }
}
