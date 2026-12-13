using TaxVision.CloudStorage.Application.CustomerAccess;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.CustomerAccess;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Un grupo de archivos sin carpeta del backfill: mismo dueno + tipo, con su conteo.</summary>
public sealed record UnfiledFileGroup(OwnerType OwnerType, Guid? OwnerId, FolderType FolderType, int Count);

/// <summary>Archivo disponible que ningún servicio declaró; también es la llave del keyset.</summary>
public sealed record UndeclaredSourceFile(Guid TenantId, Guid Id);

public interface IFileObjectRepository
{
    void Add(FileObject file);
    void Remove(FileObject file);
    Task<FileObject?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct);

    /// <summary>
    /// Lee el archivo bloqueando la fila hasta el commit de la transacción en curso: otra
    /// escritura concurrente espera, así lo comprobado sobre la fila sigue valiendo al guardar.
    /// Exige una transacción abierta.
    /// </summary>
    Task<FileObject?> GetForUpdateAsync(Guid tenantId, Guid fileId, CancellationToken ct);

    /// <summary>
    /// Listado plano del tenant (sin la papelera). <paramref name="restrictedCustomerId"/> es el
    /// limite de seguridad del portal de cliente (siempre aplicado si viene, nunca opcional);
    /// ownerType/ownerId son un filtro adicional solo para staff interno — cuando el caller es
    /// portal de cliente estos se ignoran, ya que restrictedCustomerId ya fuerza el alcance real.
    /// </summary>
    /// <summary><paramref name="assignedCustomerIds"/> null = sin filtro ABAC (portal/view_all/flag off); set (aun vacío) acota recursos Customer a su contenido.</summary>
    /// <summary><paramref name="folderType"/> null = todos menos Avatars (las fotos de perfil nunca salen en listados de documentos); Avatars solo si se pide explícito.</summary>
    Task<IReadOnlyList<FileObject>> ListAsync(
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
    );
    Task<IReadOnlyList<FileObject>> ListExpiredUploadsAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>Cross-tenant: PendingScan/Scanning encolados (o creados) antes de <paramref name="olderThanUtc"/>.</summary>
    Task<IReadOnlyList<FileObject>> ListStuckScansAsync(DateTime olderThanUtc, int take, CancellationToken ct);

    /// <summary>Cross-tenant: disponibles sin origen declarado, ordenados por (TenantId, Id) después de <paramref name="after"/>.</summary>
    Task<IReadOnlyList<UndeclaredSourceFile>> ListUndeclaredSourceFilesAsync(
        UndeclaredSourceFile? after,
        int take,
        CancellationToken ct
    );

    /// <summary>CST-5: lo mínimo para calcular la cuota de un tenant (incluye la papelera).</summary>
    Task<IReadOnlyList<QuotaFootprintInput>> ListQuotaInputsAsync(Guid tenantId, CancellationToken ct);

    /// <summary>
    /// Backfill (barrido de plataforma): tenants distintos que TIENEN al menos un archivo sin
    /// carpeta de tipo navegable — la lista exacta a migrar (ni mas ni menos). Cross-tenant.
    /// </summary>
    Task<IReadOnlyList<Guid>> DistinctTenantsWithUnfiledFilesAsync(
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    );

    /// <summary>
    /// Backfill (dry-run): agrupa los archivos SIN carpeta (FolderId null, no borrados) de un
    /// tenant por (OwnerType, OwnerId, FolderType), restringido a los FolderType navegables — la
    /// foto de lo que el backfill archivaria, sin mutar nada.
    /// </summary>
    Task<IReadOnlyList<UnfiledFileGroup>> SummarizeUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        CancellationToken ct
    );

    /// <summary>
    /// Backfill (aplicar): siguiente lote de archivos SIN carpeta (FolderId null, no borrados) de
    /// un tenant de tipo navegable, TRACKED (no AsNoTracking) para que el MoveToFolder persista en
    /// el SaveChanges del handler. Se llama en bucle hasta que devuelve vacio.
    /// </summary>
    Task<IReadOnlyList<FileObject>> NextUnfiledFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<FolderType> navigableTypes,
        int take,
        CancellationToken ct
    );

    /// <summary>Papelera de un tenant (Fase C1) — todo lo que esta en FileStatus.SoftDeleted, sin filtrar por vencimiento.</summary>
    Task<IReadOnlyList<FileObject>> ListSoftDeletedAsync(Guid tenantId, int skip, int take, CancellationToken ct);

    /// <summary>Candidatos a purga definitiva (Fase C1, cross-tenant): SoftDeleted cuyo SoftDeleteExpiresAtUtc ya paso.</summary>
    Task<IReadOnlyList<FileObject>> ListPurgeablePastRetentionAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>
    /// Fase C2 — archivos directamente dentro de una carpeta navegable (null = raiz), sin los
    /// borrados de la papelera. <paramref name="restrictedCustomerId"/> es el limite de
    /// seguridad del portal de cliente (siempre aplicado si viene, nunca opcional); ownerType/
    /// ownerId son un filtro adicional
    /// solo para staff interno — cuando el caller es portal de cliente estos se ignoran, ya
    /// que restrictedCustomerId ya fuerza el alcance real.
    /// </summary>
    /// <summary>skip/take opcionales (null = sin paginar). filter aplica tipos/año/extensión/estado y orden. assignedCustomerIds: ver <see cref="ListAsync"/>.</summary>
    Task<IReadOnlyList<FileObject>> ListInFolderAsync(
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
    );

    /// <summary>Total de archivos directos que pasan el mismo filtro que ListInFolderAsync — para la paginación.</summary>
    Task<int> CountInFolderAsync(
        Guid tenantId,
        Guid? folderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        FolderContentsFilter filter,
        bool excludeOwnerMediated,
        CancellationToken ct
    );

    /// <summary>
    /// Fase B2.1 — archivos directamente dentro de CUALQUIERA de las carpetas
    /// dadas, en una sola query (batch) — usado por la descarga ZIP de folders
    /// para resolver un subarbol completo (carpeta + descendientes) sin caer en
    /// N+1 (una query por carpeta en un loop).
    /// </summary>
    Task<IReadOnlyList<FileObject>> ListInFoldersAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    );

    /// <summary>
    /// Archivos activos (no SoftDeleted) de un conjunto de carpetas, TRACKED para mutar (usado por el
    /// borrado recursivo de carpeta, que los manda a la papelera). A diferencia de ListInFoldersAsync,
    /// no usa AsNoTracking.
    /// </summary>
    Task<IReadOnlyList<FileObject>> ListInFoldersForUpdateAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    );

    /// <summary>Papelera: archivos borrados INDIVIDUALMENTE (DeletedBatchId null) — los de carpeta se listan como su carpeta.</summary>
    /// <summary><paramref name="excludeOwnerMediated"/>: oculta lo que solo media su dueño (<see cref="FileReadGate.IsOwnerMediated(FileObject)"/>), salvo <paramref name="confirmedByOwner"/>.</summary>
    Task<IReadOnlyList<FileObject>> ListSoftDeletedLooseAsync(
        Guid tenantId,
        int skip,
        int take,
        bool excludeOwnerMediated,
        IReadOnlyCollection<Guid> confirmedByOwner,
        CancellationToken ct
    );

    /// <summary>Adjuntos de notas en la papelera, del más reciente al más antiguo: Notes decide cuáles se muestran.</summary>
    Task<IReadOnlyList<FileObject>> ListSoftDeletedNoteFilesAsync(Guid tenantId, int take, CancellationToken ct);

    /// <summary>Adjuntos de una misma nota en la papelera (TRACKED): vuelven juntos.</summary>
    Task<IReadOnlyList<FileObject>> ListSoftDeletedByNoteAsync(Guid tenantId, Guid noteId, CancellationToken ct);

    /// <summary>Archivos de un batch de borrado de carpeta (TRACKED, para restaurarlos con la carpeta).</summary>
    Task<IReadOnlyList<FileObject>> ListByDeletedBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct);

    /// <summary>Cuántos archivos hay en un batch (para el conteo que muestra la papelera).</summary>
    Task<int> CountByDeletedBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct);

    /// <summary>
    /// Batch read de (Id → OriginalName) para hidratar listas que referencian files sin cargarlos
    /// enteros — usado por el admin de CustomerAccess para mostrar el nombre junto a cada regla
    /// deny. Ignora query filters: los callers que lo usan corren fuera de scope de tenant (bus/jobs)
    /// y <paramref name="tenantId"/> es el límite real. Set vacío ⇒ diccionario vacío sin tocar BD.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    );

    /// <summary>Archivos del tenant por id, sin los de la papelera (títulos del historial). Una sola consulta.</summary>
    Task<IReadOnlyList<FileObject>> ListLiveByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    );
}

/// <summary>
/// Turno exclusivo para escanear un archivo, sin transacción ni candado sobre su fila: un duplicado sale sin
/// descargar y un borrado no espera al antivirus. Null si otro escaneo lo tiene; se suelta al liberar el turno.
/// </summary>
public interface IScanClaims
{
    Task<IAsyncDisposable?> TryClaimAsync(Guid fileId, CancellationToken ct);
}

/// <summary>Fase C2 — carpetas navegables (arbol logico, ver Domain/Folders/Folder.cs).</summary>
public interface IFolderRepository
{
    void Add(Folder folder);

    /// <summary>Usado por DeleteFolderHandler. El llamador ya validó que la carpeta está vacía (sin subfolders ni archivos directos) antes de llegar acá.</summary>
    void Remove(Folder folder);
    Task<Folder?> GetAsync(Guid tenantId, Guid folderId, CancellationToken ct);

    /// <summary>Lee la carpeta bloqueando la fila hasta el commit. Exige una transacción abierta.</summary>
    Task<Folder?> GetForUpdateAsync(Guid tenantId, Guid folderId, CancellationToken ct);

    /// <summary>
    /// Subcarpetas directas de parentFolderId (null = raiz del owner). Ver nota de
    /// ownerType/ownerId en <see cref="IFileObjectRepository.ListInFolderAsync"/> — mismo
    /// criterio de seguridad exactamente igual acá.
    /// </summary>
    /// <summary>skip/take opcionales (null = sin paginar). Orden por filter.SortKey/SortDescending (Size cae a Name), estable por Id. assignedCustomerIds: ver <see cref="IFileObjectRepository.ListAsync"/>.</summary>
    Task<IReadOnlyList<Folder>> ListSubfoldersAsync(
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
    );

    /// <summary>Total de subcarpetas directas (mismo filtro que ListSubfoldersAsync) — para la paginación.</summary>
    Task<int> CountSubfoldersAsync(
        Guid tenantId,
        Guid? parentFolderId,
        Guid? restrictedCustomerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        OwnerType? ownerType,
        Guid? ownerId,
        bool excludeOwnerMediated,
        CancellationToken ct
    );

    /// <summary>
    /// Todo el subarbol bajo relativePathPrefix (sin incluir la carpeta duena de ese
    /// path), via prefijo de RelativePath — usado para cascadear rename/move y para
    /// detectar ciclos. Recibe el path como string (no la Folder) para que el
    /// llamador pueda pasar el path ANTERIOR a una mutacion sin que un Rename/
    /// Reparent ya aplicado en memoria lo pise antes de consultar.
    /// </summary>
    Task<IReadOnlyList<Folder>> ListByPathPrefixAsync(Guid tenantId, string relativePathPrefix, CancellationToken ct);

    /// <summary>
    /// El chequeo de unicidad de Name ahora tambien scopea por dueno: antes
    /// solo miraba (TenantId, ParentFolderId, Name), asi que dos duenos distintos (ej. dos
    /// clientes) no podian tener cada uno un folder raiz "Documentos" sin chocar entre si
    /// con un falso NameAlreadyExists. Gap real auditado, ver FolderCategory.cs.
    /// </summary>
    Task<bool> NameExistsUnderParentAsync(
        Guid tenantId,
        Guid? parentFolderId,
        string name,
        OwnerType ownerType,
        Guid? ownerId,
        Guid? excludeFolderId,
        CancellationToken ct
    );

    /// <summary>La carpeta viva con ese nombre bajo ese padre y dueño: la ganadora de una carrera de alta.</summary>
    Task<Folder?> GetByNameUnderParentAsync(
        Guid tenantId,
        Guid? parentFolderId,
        string name,
        OwnerType ownerType,
        Guid? ownerId,
        CancellationToken ct
    );

    /// <summary>
    /// Lookup del get-or-create por (dueno, categoria), respaldado por el
    /// indice unico filtrado IX_Folders_Owner_Category. Usado por CreateFolderHandler tanto
    /// para el pre-check optimista como para el fallback tras un ConflictException (carrera
    /// real entre dos requests concurrentes creando la misma categoria).
    /// </summary>
    Task<Folder?> GetByOwnerAndCategoryAsync(
        Guid tenantId,
        OwnerType ownerType,
        Guid? ownerId,
        string category,
        CancellationToken ct
    );

    /// <summary>
    /// TODO el arbol de un tenant (o de un dueno especifico) en una sola
    /// query plana, sin paginar por nivel — lo consume GetFolderTreeHandler para armar el
    /// arbol completo en memoria (sidebar expandible). ownerType/ownerId nulos = todo el
    /// tenant (solo para staff interno, nunca para portal de cliente — ver el handler).
    /// </summary>
    Task<IReadOnlyList<Folder>> ListAllForOwnerScopeAsync(
        Guid tenantId,
        OwnerType? ownerType,
        Guid? ownerId,
        IReadOnlyCollection<Guid>? assignedCustomerIds,
        CancellationToken ct
    );

    // ---------- Papelera de carpetas (soft-delete por batch) ----------

    /// <summary>Raíces borradas del tenant (una entrada por carpeta en la papelera), paginado.</summary>
    Task<IReadOnlyList<Folder>> ListSoftDeletedRootsAsync(Guid tenantId, int skip, int take, CancellationToken ct);

    /// <summary>Todas las carpetas de un batch de borrado (TRACKED, para restaurar o purgar).</summary>
    Task<IReadOnlyList<Folder>> ListBatchAsync(Guid tenantId, Guid batchId, CancellationToken ct);

    /// <summary>Raíces borradas cuya retención venció (cross-tenant, job de purga). TRACKED.</summary>
    Task<IReadOnlyList<Folder>> ListPurgeableRootsPastRetentionAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>
    /// Batch read de (Id → Name) para hidratar listas que referencian folders sin cargarlos enteros —
    /// usado por el admin de CustomerAccess para mostrar el nombre junto a cada regla deny. Ignora
    /// query filters por la misma razón que el resto del repo. Set vacío ⇒ diccionario vacío sin tocar BD.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> ListNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct
    );
}

public interface IStorageLimitRepository
{
    void Add(TenantStorageLimit limit);
    Task<TenantStorageLimit?> GetAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Lee la fila con UPDLOCK/HOLDLOCK (exige transacción): frena Reserve/Commit del tenant mientras tanto.</summary>
    Task<TenantStorageLimit?> GetForUpdateAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Estado y tamaño de un archivo para recalcular la cuota (ScanReport solo si está bloqueado).</summary>
public sealed record QuotaFootprintInput(
    FileStatus Status,
    FileStatus? StatusBeforeSoftDelete,
    string? ScanReport,
    long SizeBytes
)
{
    public QuotaFootprint Footprint =>
        FileObject.FootprintOf(FileObject.EffectiveStatusOf(Status, StatusBeforeSoftDelete), ScanReport);
}

public interface IStoragePolicyRepository
{
    void Add(TaxVision.CloudStorage.Domain.Providers.TenantStoragePolicy policy);
    Task<TaxVision.CloudStorage.Domain.Providers.TenantStoragePolicy?> GetAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<string>> ListConnectedProviderIdsAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Fase C3 — links de compartir (nucleo publico/privado, ver Domain/Sharing/ShareLink.cs).</summary>
public interface IShareLinkRepository
{
    void Add(ShareLink link);

    /// <summary>Gestion autenticada (revocar, cambiar expiracion, listar) — siempre filtrado por tenant.</summary>
    Task<ShareLink?> GetAsync(Guid tenantId, Guid id, CancellationToken ct);

    /// <summary>
    /// Resolucion de un token entrante (publico o privado): el token no codifica
    /// TenantId, asi que esta busqueda es deliberadamente cross-tenant — el
    /// aislamiento lo aplica el handler despues, comparando link.TenantId contra
    /// el tenant del JWT (privado) o la regla de Visibility (publico).
    /// </summary>
    Task<ShareLink?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct);

    Task<IReadOnlyList<ShareLink>> ListForResourceAsync(
        Guid tenantId,
        Guid resourceId,
        ShareResourceType resourceType,
        CancellationToken ct
    );

    Task<IReadOnlyList<ShareLink>> ListSharedWithUserAsync(
        Guid tenantId,
        Guid userId,
        int skip,
        int take,
        CancellationToken ct
    );

    Task<IReadOnlyList<ShareLink>> ListSharedWithCustomerAsync(
        Guid tenantId,
        Guid customerId,
        int skip,
        int take,
        CancellationToken ct
    );

    /// <summary>
    /// Fase C4 — links Visibility.Public activos de tipo Folder cuyo ResourceId
    /// esta en folderIds (la carpeta destino + toda su cadena de ancestros) —
    /// usado por MoveFileToFolderHandler para decidir si alertar. El llamador
    /// filtra por IsRecursive segun si el link es la carpeta directa o un
    /// ancestro (ver MoveFileToFolderHandler.AlertActivePublicFolderShares).
    /// </summary>
    Task<IReadOnlyList<ShareLink>> ListActivePublicFolderSharesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> folderIds,
        CancellationToken ct
    );

    /// <summary>
    /// De un conjunto de recursos (archivos y/o carpetas), cuáles tienen al menos un link de compartir
    /// utilizable ahora (Active, sin expirar y sin agotar accesos). Alimenta el indicador "compartido"
    /// del listado — una sola consulta para toda la página, sin importar la visibilidad del link.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListResourceIdsWithActiveShareAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> resourceIds,
        DateTime nowUtc,
        CancellationToken ct
    );

    /// <summary>
    /// Links ACTIVOS que creó <paramref name="createdByUserId"/> — para revocarlos al retirar (offboard)
    /// a ese empleado: un link público de alguien que ya no está no debe seguir vivo. Tracked (se revocan).
    /// </summary>
    Task<IReadOnlyList<ShareLink>> ListActiveByCreatorAsync(Guid tenantId, Guid createdByUserId, CancellationToken ct);

    /// <summary>Links ACTIVOS donde el usuario es destinatario, con sus Recipients y tracked (retiro).</summary>
    Task<IReadOnlyList<ShareLink>> ListActiveWithUserRecipientAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Cuántos links ACTIVOS creó el empleado (mismo filtro que ListActiveByCreatorAsync, sin
    /// materializar) — pre-flight de impacto al retirarlo.</summary>
    Task<int> CountActiveByCreatorAsync(Guid tenantId, Guid createdByUserId, CancellationToken ct);
}

/// <summary>Fase C3 — hash de la contrasena opcional de un link publico. Mismo esquema PBKDF2 que Auth.IPasswordHasher.</summary>
public interface IShareLinkPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public interface IStorageAuditRepository
{
    void Add(StorageAccessLog log);
    Task<IReadOnlyList<StorageAccessLog>> ListAsync(Guid tenantId, int skip, int take, CancellationToken ct);

    // F2-03 (CP-17, D-41): borra hasta batchSize accesos anteriores al corte, de todas las oficinas.
    Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct);
}

/// <summary>Fase L1.3 — expedientes DMCA (ver Domain/Legal/DmcaNotice.cs).</summary>
public interface IDmcaNoticeRepository
{
    void Add(DmcaNotice notice);
    Task<DmcaNotice?> GetAsync(Guid tenantId, Guid id, CancellationToken ct);

    /// <summary>Evita registrar un segundo takedown activo (Received/CounterNoticeSubmitted) contra el mismo archivo mientras el primero sigue abierto.</summary>
    Task<bool> HasActiveNoticeForFileAsync(Guid tenantId, Guid fileId, CancellationToken ct);
}

public interface IObjectStorage
{
    Task<PresignedUpload> CreateUploadPolicyAsync(
        string bucket,
        string objectKey,
        string contentType,
        long exactSizeBytes,
        TimeSpan lifetime,
        CancellationToken ct
    );
    Task<Uri> PresignGetAsync(string bucket, string objectKey, TimeSpan lifetime, CancellationToken ct);

    /// <summary>
    /// Fase C4 (completitud) — igual que el overload de arriba, pero fuerza el
    /// Content-Disposition de la respuesta via el query param response-content-
    /// disposition que S3/MinIO reconoce en un presigned GET (RFC — no requiere
    /// que el objeto en si tenga otro Content-Disposition guardado). Usado por
    /// ResolvePublicShareHandler/ResolvePrivateShareHandler para diferenciar
    /// SharePermission.View/Preview (inline, se renderiza en el browser) de
    /// SharePermission.Download (attachment, fuerza la descarga) — antes ambos
    /// devolvian exactamente la misma URL, haciendo el Permission decorativo.
    /// </summary>
    Task<Uri> PresignGetAsync(
        string bucket,
        string objectKey,
        TimeSpan lifetime,
        string contentDisposition,
        CancellationToken ct
    );
    Task<long> GetSizeAsync(string bucket, string objectKey, CancellationToken ct);
    Task<bool> ExistsAsync(string bucket, string objectKey, CancellationToken ct);
    Task DownloadAsync(string bucket, string objectKey, Stream destination, CancellationToken ct);
    Task CopyAsync(string sourceBucket, string objectKey, string destinationBucket, CancellationToken ct);

    /// <summary>Fase D0 — copia entre buckets renombrando la key (el objeto de origen vive en la key propia del servicio llamador, no en la key canonica de CloudStorage).</summary>
    Task CopyAsync(
        string sourceBucket,
        string sourceObjectKey,
        string destinationBucket,
        string destinationObjectKey,
        CancellationToken ct
    );
    Task DeleteAsync(string bucket, string objectKey, CancellationToken ct);

    /// <summary>Etiqueta la versión actual del objeto (p.ej. kind=avatar, que filtra la regla de lifecycle del bucket).</summary>
    Task SetObjectTagsAsync(
        string bucket,
        string objectKey,
        IReadOnlyDictionary<string, string> tags,
        CancellationToken ct
    );

    /// <summary>
    /// Borra TODAS las versiones del objeto (bucket con versionado): un DeleteAsync solo deja un delete
    /// marker y los bytes siguen en la versión no actual. Para datos personales (fotos de perfil).
    /// </summary>
    Task DeleteAllVersionsAsync(string bucket, string objectKey, CancellationToken ct);
}

/// <summary>Etiquetas de objeto que gobiernan el ciclo de vida en MinIO.</summary>
public static class StorageObjectTags
{
    public const string KindKey = "kind";
    public const string AvatarKind = "avatar";

    /// <summary>Lo filtra la regla de lifecycle del bucket principal (versiones no actuales expiran a 1 día).</summary>
    public static IReadOnlyDictionary<string, string> Avatar { get; } =
        new Dictionary<string, string> { [KindKey] = AvatarKind };
}

/// <summary>
/// CST-18: evidencia de cuarentena cuya fila ya se purgó. Se copia bajo este prefijo (objeto nuevo) para que
/// la regla de lifecycle cuente los días desde la purga.
/// </summary>
public static class QuarantinePurgedObjects
{
    public const string Prefix = "purged/";

    public static string KeyFor(string objectKey) => Prefix + objectKey;
}

/// <summary>
/// Fase U — presigned multipart upload (initiate/complete/abort). Puerto separado
/// de <see cref="IObjectStorage"/> a proposito: usa un SDK distinto (AWSSDK.S3,
/// no el SDK "Minio" que respalda IObjectStorage) porque el SDK "Minio" no expone
/// publicamente los primitivos de multipart presign (verificado — son `internal`
/// en la libreria). Mismo servidor MinIO por debajo, cliente REST distinto.
/// </summary>
public interface IMultipartUploadStorage
{
    Task<MultipartUploadInitiation> InitiateAsync(
        string bucket,
        string objectKey,
        string contentType,
        long totalSizeBytes,
        long partSizeBytes,
        TimeSpan urlLifetime,
        CancellationToken ct
    );

    Task CompleteAsync(
        string bucket,
        string objectKey,
        string uploadId,
        IReadOnlyList<MultipartPart> parts,
        CancellationToken ct
    );

    /// <summary>Libera las partes ya subidas de un upload que nunca se completo (expiro o el cliente lo abandono).</summary>
    Task AbortAsync(string bucket, string objectKey, string uploadId, CancellationToken ct);
}

public sealed record MultipartUploadInitiation(string UploadId, IReadOnlyList<MultipartPartUploadUrl> Parts);

public sealed record MultipartPartUploadUrl(int PartNumber, Uri UploadUrl);

/// <summary>ETag que MinIO devuelve al subir cada parte — el cliente lo manda de vuelta en el complete.</summary>
public sealed record MultipartPart(int PartNumber, string ETag);

public sealed record PresignedUpload(Uri Url, IReadOnlyDictionary<string, string> FormData);

public interface IVirusScanner
{
    Task<VirusScanResult> ScanAsync(Stream content, CancellationToken ct);
}

public sealed record VirusScanResult(VirusScanVerdict Verdict, string Report)
{
    public static VirusScanResult Clean(string report = "Clean") => new(VirusScanVerdict.Clean, report);

    public static VirusScanResult Infected(string report) => new(VirusScanVerdict.Infected, report);

    public static VirusScanResult Error(string report) => new(VirusScanVerdict.Error, report);
}

public enum VirusScanVerdict
{
    Clean,
    Infected,
    Error,
}

/// <summary>El antivirus no dio veredicto: fallo transitorio, Wolverine reintenta (no es ArgumentException, que iría a la DLQ).</summary>
public sealed class VirusScanUnavailableException(string message) : Exception(message);

public interface IFileContentInspector
{
    Task<InspectedContent> InspectAsync(Stream content, string originalName, CancellationToken ct);
}

/// <summary>
/// Escaneo de CONTENIDO (no virus — eso es <see cref="IVirusScanner"/>): contenido sexual segun la
/// politica de moderacion de plataforma (T-20). La implementacion (<c>ContentModerationScanner</c>)
/// decide con los umbrales en BD si aplica, y devuelve uno de los 3 verdicts que maneja
/// <c>ScanFileHandler</c>. Corre SIEMPRE (no hay flag por tenant), igual que <see cref="IVirusScanner"/>.
/// </summary>
public interface IContentScanner
{
    Task<ContentScanResult> ScanAsync(Stream content, ContentScanContext context, CancellationToken ct);
}

/// <param name="DetectedContentType">Tipo detectado por el inspector (nunca el declarado): decide si se escanea.</param>
public sealed record ContentScanContext(
    Guid TenantId,
    Guid FileId,
    OwnerType OwnerType,
    string OriginalName,
    string DetectedContentType,
    FolderType FolderType
);

public sealed record ContentScanResult(ContentScanVerdict Verdict, string? Reason)
{
    public static ContentScanResult Clean() => new(ContentScanVerdict.Clean, null);

    public static ContentScanResult PolicyViolation(string reason) => new(ContentScanVerdict.PolicyViolation, reason);

    public static ContentScanResult Uncertain(string reason) => new(ContentScanVerdict.Uncertain, reason);
}

public enum ContentScanVerdict
{
    Clean,
    PolicyViolation,
    Uncertain,
}

public sealed record InspectedContent(
    string ContentType,
    string Sha256,
    bool IsSafe = true,
    string? RejectionReason = null
);

public interface IObjectKeyBuilder
{
    BuildingBlocks.Results.Result<ObjectKey> Build(
        Guid fileId,
        Guid tenantId,
        OwnerType ownerType,
        Guid? ownerId,
        FolderType folderType,
        int? taxYear,
        string originalName
    );
}

public interface ISystemClock
{
    DateTime UtcNow { get; }
}

public sealed record RequestAuditContext(string? IpAddress, string? UserAgent, string CorrelationId);

/// <summary>
/// Scope del actor para los handlers. Los dos primeros (portal + customerId) salen directos del JWT y
/// definen el aislamiento del portal; <see cref="AssignedCustomerIds"/> y <see cref="BypassAssignmentFilter"/>
/// los puebla el resolver async en el controller (consulta a la proyección de asignaciones + permiso
/// <c>customers.view_all</c>) solo para las queries de staff que listan recursos — las construcciones
/// existentes dejan Bypass=true, manteniendo el comportamiento anterior intacto.
/// </summary>
public sealed record StorageActorScope(bool IsCustomerPortal, Guid? CustomerId)
{
    /// <summary>TenantId del portal — necesario para resolver reglas tenant-scope (key = <c>(TenantScope, TenantId)</c>).</summary>
    public Guid TenantId { get; init; } = Guid.Empty;

    /// <summary>True si el token es M2M (actor_type=Service). Solo un servicio puede subir a carpetas reservadas (Avatars).</summary>
    public bool IsService { get; init; }

    /// <summary>Clientes visibles cuando <see cref="BypassAssignmentFilter"/>=false; set vacío ⇒ solo recursos no-Customer.</summary>
    public IReadOnlyCollection<Guid> AssignedCustomerIds { get; init; } = [];

    /// <summary>Usuario de esas asignaciones: el resumen Documents lo cruza en SQL contra la proyección. Null fuera del recorte.</summary>
    public Guid? AssignedUserId { get; init; }

    /// <summary>Default true = sin filtro de asignación (flag off, view_all, o portal); false solo cuando el resolver cargó <see cref="AssignedCustomerIds"/>.</summary>
    public bool BypassAssignmentFilter { get; init; } = true;

    /// <summary>Reglas deny precargadas solo para portal cuando el flag per-item está on; staff siempre vacío. Deny gana a allow.</summary>
    public IReadOnlyDictionary<
        (AccessResourceType ResourceType, Guid ResourceId),
        IReadOnlyCollection<CustomerAccessRuleView>
    > DenyRules { get; init; } =
        new Dictionary<(AccessResourceType, Guid), IReadOnlyCollection<CustomerAccessRuleView>>();

    /// <summary>Módulos que el personal puede leer (<see cref="FileReadGate"/>). Null = sin compuerta (flag off, portal o servicio).</summary>
    public IReadOnlySet<FileReadSurface>? ReadableSurfaces { get; init; }

    /// <summary>Persona con la compuerta "solo por su dueño" encendida (<see cref="FileReadGate.IsOwnerMediated(FileObject)"/>). Nunca para un servicio.</summary>
    public bool HidesOwnerMediated { get; init; }

    /// <summary>Cliente del portal de una oficina cerrada: también abre el PDF vigente de sus propias facturas.</summary>
    public bool ReadsOwnInvoices { get; init; }

    // Origen declarado por Billing: servicio, rol del PDF vigente y cliente de la factura.
    private bool IsOwnInvoice(FileObject file) =>
        ReadsOwnInvoices
        && IsCustomerPortal
        && CustomerId.HasValue
        && file.OwnerType == OwnerType.Invoice
        && file.SourceService == "billing"
        && file.SourceRole == "invoice_pdf"
        && file.RelatedCustomerId == CustomerId;

    /// <summary>Lo que esta persona no puede ver aunque tenga los permisos de CloudStorage: lo media su dueño.</summary>
    public bool HidesOwnerMediatedFile(FileObject file) =>
        HidesOwnerMediated && !IsService && FileReadGate.IsOwnerMediated(file);

    public bool HidesOwnerMediatedFolder(Folder folder) =>
        HidesOwnerMediated && !IsService && FileReadGate.IsOwnerMediated(folder);

    /// <summary>Valor para los listados del repositorio: excluir en SQL lo que media su dueño.</summary>
    public bool ExcludesOwnerMediated => HidesOwnerMediated && !IsService;

    public bool CanCreate(OwnerType ownerType, Guid? ownerId) =>
        !IsCustomerPortal || (CustomerId.HasValue && ownerType == OwnerType.Customer && ownerId == CustomerId);

    public bool CanAccess(FileObject file) =>
        (CanCreate(file.OwnerType, file.OwnerId) || IsOwnInvoice(file))
        && IsAllowedByAssignment(file.OwnerType, file.OwnerId)
        && IsAllowedBySource(file.OwnerType)
        && !HidesOwnerMediatedFile(file)
        && !IsHiddenForPortal(AccessResourceType.File, file.Id);

    /// <summary>Fase C2 — misma regla de aislamiento que los archivos, aplicada a carpetas.</summary>
    public bool CanAccess(Folder folder) =>
        CanCreate(folder.OwnerType, folder.OwnerId)
        && IsAllowedByAssignment(folder.OwnerType, folder.OwnerId)
        && !HidesOwnerMediatedFolder(folder)
        && !IsHiddenForPortal(AccessResourceType.Folder, folder.Id);

    /// <summary>
    /// Deny (solo portal): true si hay una regla deny para esa (tipo, id, capability) O si hay una
    /// regla tenant-scope ((TenantScope, TenantId)) para esa capability — preset del cliente que
    /// aplica a todos sus recursos. Los dos niveles suman (deny gana a allow).
    /// </summary>
    public bool IsDeniedForPortal(AccessResourceType resourceType, Guid resourceId, AccessCapability capability)
    {
        if (!IsCustomerPortal)
            return false;
        if (DenyRules.TryGetValue((resourceType, resourceId), out var set) && set.Any(r => r.Capability == capability))
            return true;
        // Preset tenant-scope: aplica a cualquier (File/Folder) del portal. Se omite si la lookup YA es tenant-scope.
        return resourceType != AccessResourceType.TenantScope
            && DenyRules.TryGetValue((AccessResourceType.TenantScope, TenantId), out var tsSet)
            && tsSet.Any(r => r.Capability == capability);
    }

    /// <summary>Reason preferida: primer per-item con reason no-null; si no, primer tenant-scope con reason no-null; null si ninguno.</summary>
    public string? DenyReasonFor(AccessResourceType resourceType, Guid resourceId, AccessCapability capability)
    {
        if (!IsCustomerPortal)
            return null;
        if (DenyRules.TryGetValue((resourceType, resourceId), out var set))
        {
            var reason = set.Where(r => r.Capability == capability)
                .OrderBy(r => r.SetAtUtc)
                .Select(r => r.Reason)
                .FirstOrDefault(r => r != null);
            if (reason is not null)
                return reason;
        }
        if (
            resourceType != AccessResourceType.TenantScope
            && DenyRules.TryGetValue((AccessResourceType.TenantScope, TenantId), out var tsSet)
        )
        {
            return tsSet
                .Where(r => r.Capability == capability)
                .OrderBy(r => r.SetAtUtc)
                .Select(r => r.Reason)
                .FirstOrDefault(r => r != null);
        }
        return null;
    }

    /// <summary>
    /// Visible/Preview deny en portal ⇒ "no existe": lista oculta el item y GetById devuelve NotFound.
    /// Para TenantScope esto se vuelve "preset oculta todo" — <see cref="IsDeniedForPortal"/> ya lo
    /// propaga a cada item.
    /// </summary>
    public bool IsHiddenForPortal(AccessResourceType resourceType, Guid resourceId) =>
        IsDeniedForPortal(resourceType, resourceId, AccessCapability.Visible)
        || IsDeniedForPortal(resourceType, resourceId, AccessCapability.Preview);

    /// <summary>True si el portal tiene al menos una regla deny cargada — permite al handler saltar el filtro cuando no aplica.</summary>
    public bool HasAnyPortalDenyRules => IsCustomerPortal && DenyRules.Count > 0;

    /// <summary>Filtro ABAC: solo aplica a staff cuando el resolver cargó el set (BypassAssignmentFilter=false).</summary>
    private bool IsAllowedByAssignment(OwnerType ownerType, Guid? ownerId) =>
        IsCustomerPortal
        || BypassAssignmentFilter
        || ownerType != OwnerType.Customer
        || (ownerId.HasValue && AssignedCustomerIds.Contains(ownerId.Value));

    private bool IsAllowedBySource(OwnerType ownerType) =>
        IsCustomerPortal
        || IsService
        || ReadableSurfaces is null
        || FileReadGate.SurfaceOf(ownerType) is not { } surface
        || ReadableSurfaces.Contains(surface);
}
