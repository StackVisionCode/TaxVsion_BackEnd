using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Files.Events;

namespace TaxVision.CloudStorage.Domain.Files;

public sealed class FileObject : AggregateRoot
{
    private FileObject() { }

    public OwnerType OwnerType { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Dueño polimórfico (OwnerType); con User, el staff con permiso lo sigue viendo: no hay acceso por usuario."
    )]
    public Guid? OwnerId { get; private set; }
    public FolderType FolderType { get; private set; }
    public int? TaxYear { get; private set; }

    /// <summary>Fase C2 — carpeta navegable donde vive el archivo (null = raiz). No afecta ObjectKey/MinIO.</summary>
    public Guid? FolderId { get; private set; }

    /// <summary>
    /// Fase C4 — cuando entro a FolderId (null si FolderId es null). Distinto de
    /// CreatedAtUtc: un archivo puede subirse mucho antes de moverse a una
    /// carpeta. FolderShareCoverage lo usa para decidir si un ShareLink de
    /// carpeta con AppliesToFutureItems=false ya lo cubria al crearse el link.
    /// </summary>
    public DateTime? FolderAssignedAtUtc { get; private set; }
    public string ObjectKey { get; private set; } = default!;
    public string OriginalName { get; private set; } = default!;
    public string DeclaredContentType { get; private set; } = default!;
    public string? DetectedContentType { get; private set; }
    public long SizeBytes { get; private set; }
    public string? ChecksumSha256 { get; private set; }
    public FileStatus Status { get; private set; }
    public string? ScanReport { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UploadExpiresAtUtc { get; private set; }
    public DateTime? ScannedAtUtc { get; private set; }
    public DateTime? SoftDeletedAtUtc { get; private set; }
    public DateTime? SoftDeleteExpiresAtUtc { get; private set; }
    public bool IsLegalHeld { get; private set; }

    /// <summary>
    /// Status que tenía el archivo justo antes de mandarse a la papelera. Permite borrar archivos
    /// bloqueados/en proceso y, si se restauran, devolverlos a su estado real (un infectado vuelve a
    /// bloqueado, no a Available). Null salvo mientras está SoftDeleted.
    /// </summary>
    public FileStatus? StatusBeforeSoftDelete { get; private set; }

    /// <summary>
    /// Si el archivo llegó a la papelera como parte del borrado de una carpeta, este es el id del
    /// batch (== id de la carpeta raíz borrada). Permite restaurar la carpeta con sus archivos en
    /// bloque y que el archivo NO aparezca suelto en la papelera. Null si se borró individualmente.
    /// </summary>
    public Guid? DeletedBatchId { get; private set; }

    /// <summary>
    /// Fase U — id de la sesion de multipart upload en S3/MinIO (null para uploads
    /// de un solo POST). Se necesita para poder llamar AbortMultipartUpload si el
    /// cliente nunca completa o si Complete falla: sin este id, un upload multiparte
    /// abandonado deja las partes ya subidas huerfanas en MinIO para siempre (Delete
    /// normal no hace nada porque el objeto ensamblado todavia no existe).
    /// </summary>
    public string? MultipartUploadId { get; private set; }

    /// <summary>Cuándo se encoló el último escaneo; el rescate de atascados mide desde aquí.</summary>
    public DateTime? ScanQueuedAtUtc { get; private set; }

    /// <summary>Reencolados hechos por el rescate de escaneos atascados.</summary>
    public int ScanAttemptCount { get; private set; }

    /// <summary>Servicio que guardó o declaró el archivo. Informativo: no decide autorización.</summary>
    public string? SourceService { get; private set; }

    /// <summary>Recurso de negocio del que nace el archivo, declarado por su servicio dueño.</summary>
    public string? SourceResourceType { get; private set; }
    public Guid? SourceResourceId { get; private set; }
    public string? SourceRole { get; private set; }

    /// <summary>Cliente al que pertenece. Con dueño Customer es siempre <see cref="OwnerId"/>.</summary>
    public Guid? RelatedCustomerId { get; private set; }

    /// <summary>Cuándo ocurrió la última declaración aplicada: una más vieja no la pisa.</summary>
    public DateTime? SourceDeclaredAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public const string TakedownReport = "Blocked by DMCA takedown notice.";

    /// <summary>Estado real del objeto: el previo al borrado si está en la papelera (igual que Restore).</summary>
    public FileStatus EffectiveStatus => EffectiveStatusOf(Status, StatusBeforeSoftDelete);

    public static FileStatus EffectiveStatusOf(FileStatus status, FileStatus? statusBeforeSoftDelete) =>
        status == FileStatus.SoftDeleted ? statusBeforeSoftDelete ?? FileStatus.Available : status;

    /// <summary>Lo que cuenta contra la cuota según el estado efectivo.</summary>
    public QuotaFootprint QuotaFootprint => FootprintOf(EffectiveStatus, ScanReport);

    /// <summary>
    /// Regla única de cuota (CST-5): Available y el bloqueo DMCA (venía de Available) usan; lo pendiente
    /// reserva; infectado, revisión, ScanFailed y bloqueo de moderación no cuentan.
    /// </summary>
    public static QuotaFootprint FootprintOf(FileStatus effectiveStatus, string? scanReport) =>
        effectiveStatus switch
        {
            FileStatus.Available => QuotaFootprint.Used,
            FileStatus.BlockedByPolicy when scanReport == TakedownReport => QuotaFootprint.Used,
            FileStatus.PendingUpload or FileStatus.PendingScan or FileStatus.Scanning => QuotaFootprint.Reserved,
            _ => QuotaFootprint.None,
        };

    public static Result<FileObject> Register(
        Guid id,
        Guid tenantId,
        OwnerType ownerType,
        Guid? ownerId,
        FolderType folderType,
        int? taxYear,
        ObjectKey objectKey,
        string originalName,
        string contentType,
        long sizeBytes,
        Guid createdBy,
        DateTime nowUtc,
        DateTime uploadExpiresAtUtc
    )
    {
        if (sizeBytes <= 0)
            return Result.Failure<FileObject>(FileErrors.InvalidSize);
        if (folderType.RequiresYear() && taxYear is null)
            return Result.Failure<FileObject>(FileErrors.YearRequired);
        if (ownerType != OwnerType.Tenant && ownerId is null)
            return Result.Failure<FileObject>(FileErrors.OwnerRequired);

        var file = new FileObject
        {
            Id = id,
            OwnerType = ownerType,
            OwnerId = ownerId,
            FolderType = folderType,
            TaxYear = taxYear,
            ObjectKey = objectKey.Value,
            OriginalName = originalName,
            DeclaredContentType = contentType,
            SizeBytes = sizeBytes,
            Status = FileStatus.PendingUpload,
            CreatedBy = createdBy,
            CreatedAtUtc = nowUtc,
            UploadExpiresAtUtc = uploadExpiresAtUtc,
            RelatedCustomerId = ownerType == OwnerType.Customer ? ownerId : null,
        };
        file.SetTenant(tenantId);
        return Result.Success(file);
    }

    /// <summary>Fase U — registra el UploadId devuelto por IMultipartUploadStorage.InitiateAsync, para poder abortarlo despues si nunca se completa.</summary>
    public Result AttachMultipartUpload(string uploadId)
    {
        if (Status != FileStatus.PendingUpload)
            return Result.Failure(FileErrors.InvalidTransition);
        MultipartUploadId = uploadId;
        return Result.Success();
    }

    public Result MarkPendingScan(DateTime nowUtc)
    {
        if (Status != FileStatus.PendingUpload)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.PendingScan;
        ScanQueuedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>El rescate vuelve a encolar un escaneo atascado, con tope de intentos.</summary>
    public Result RequeueScan(DateTime nowUtc, int maxAttempts)
    {
        if (Status is not (FileStatus.PendingScan or FileStatus.Scanning))
            return Result.Failure(FileErrors.InvalidTransition);
        if (ScanAttemptCount >= maxAttempts)
            return Result.Failure(FileErrors.ScanAttemptsExhausted);
        ScanAttemptCount++;
        ScanQueuedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>PlatformAdmin vuelve a pedir el escaneo de un ScanFailed (el handler ya reservó la cuota).</summary>
    public Result RequestRescan(DateTime nowUtc)
    {
        if (Status != FileStatus.ScanFailed)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.PendingScan;
        ScanQueuedAtUtc = nowUtc;
        ScanAttemptCount = 0;
        return Result.Success();
    }

    /// <summary>
    /// PlatformAdmin vuelve a pedir el escaneo de uno atascado (PendingScan/Scanning desde antes de
    /// <paramref name="stuckBeforeUtc"/>). La reserva de cuota sigue vigente; los intentos vuelven a cero.
    /// </summary>
    public Result RequestStuckRescan(DateTime nowUtc, DateTime stuckBeforeUtc)
    {
        if (Status is not (FileStatus.PendingScan or FileStatus.Scanning))
            return Result.Failure(FileErrors.InvalidTransition);
        if ((ScanQueuedAtUtc ?? CreatedAtUtc) > stuckBeforeUtc)
            return Result.Failure(FileErrors.ScanNotStuck);
        Status = FileStatus.PendingScan;
        ScanQueuedAtUtc = nowUtc;
        ScanAttemptCount = 0;
        return Result.Success();
    }

    /// <summary>El rescate da por perdido un escaneo (sin blob o sin intentos); queda ScanFailed.</summary>
    public Result MarkScanAbandoned(string report, DateTime nowUtc, string reason, string? correlationId = null)
    {
        if (Status is not (FileStatus.PendingScan or FileStatus.Scanning))
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.ScanFailed;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseScanFailed(reason, correlationId);
        return Result.Success();
    }

    public Result MarkScanning()
    {
        if (Status == FileStatus.Scanning)
            return Result.Success();
        if (Status is not (FileStatus.PendingScan or FileStatus.ScanFailed))
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.Scanning;
        ScanReport = null;
        return Result.Success();
    }

    public Result RejectUpload(string report, DateTime nowUtc)
    {
        if (Status != FileStatus.PendingUpload)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.ScanFailed;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result ExpireUpload(DateTime nowUtc)
    {
        if (Status != FileStatus.PendingUpload || UploadExpiresAtUtc > nowUtc)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.ScanFailed;
        ScanReport = "Upload reservation expired before completion.";
        ScannedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <param name="portalCustomerId">Cliente que lo subió desde el portal, si lo hubo.</param>
    public Result MarkAvailable(
        ChecksumSha256 checksum,
        string detectedContentType,
        DateTime nowUtc,
        string? correlationId = null,
        Guid? portalCustomerId = null
    )
    {
        if (Status != FileStatus.Scanning)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.Available;
        ChecksumSha256 = checksum.Value;
        DetectedContentType = detectedContentType;
        ScanReport = "Clean";
        ScannedAtUtc = nowUtc;
        // Ni Client Forms ni una foto de perfil o de vehículo son "el cliente subió un documento".
        RaiseBecameAvailable(
            detectedContentType,
            correlationId,
            FolderType is FolderType.ClientForms or FolderType.Avatars or FolderType.VehiclePhotos
                ? null
                : portalCustomerId
        );
        return Result.Success();
    }

    public Result MarkInfected(string report, string detectedContentType, DateTime nowUtc, string? correlationId = null)
    {
        if (Status != FileStatus.Scanning)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.Infected;
        DetectedContentType = detectedContentType;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseQuarantined(FileQuarantineKind.Infected, report, correlationId);
        return Result.Success();
    }

    public Result MarkScanFailed(string report, DateTime nowUtc, string reason, string? correlationId = null)
    {
        if (Status != FileStatus.Scanning)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.ScanFailed;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseScanFailed(reason, correlationId);
        return Result.Success();
    }

    public Result MarkBlockedByPolicy(
        string report,
        string detectedContentType,
        DateTime nowUtc,
        string? correlationId = null
    )
    {
        if (Status != FileStatus.Scanning)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.BlockedByPolicy;
        DetectedContentType = detectedContentType;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseQuarantined(FileQuarantineKind.BlockedByPolicy, report, correlationId);
        return Result.Success();
    }

    /// <summary>Guarda el checksum ya calculado: si el revisor aprueba, el archivo pasa a Available sin volver a leerlo.</summary>
    public Result MarkPendingReview(
        string report,
        string detectedContentType,
        ChecksumSha256 checksum,
        DateTime nowUtc,
        string? correlationId = null
    )
    {
        if (Status != FileStatus.Scanning)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.PendingReview;
        DetectedContentType = detectedContentType;
        ChecksumSha256 = checksum.Value;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseQuarantined(FileQuarantineKind.PendingReview, report, correlationId);
        return Result.Success();
    }

    /// <summary>Revisión humana: el revisor de plataforma confirma que el contenido es apto.</summary>
    public Result ApproveReview(DateTime nowUtc, string? correlationId = null)
    {
        if (Status != FileStatus.PendingReview || ChecksumSha256 is null)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.Available;
        ScanReport = "Approved after content review.";
        ScannedAtUtc = nowUtc;
        RaiseBecameAvailable(DetectedContentType ?? DeclaredContentType, correlationId, portalCustomerId: null);
        return Result.Success();
    }

    /// <summary>Revisión humana: el revisor confirma que viola la política; queda bloqueado en cuarentena.</summary>
    public Result RejectReview(string report, DateTime nowUtc, string? correlationId = null)
    {
        if (Status != FileStatus.PendingReview)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.BlockedByPolicy;
        ScanReport = report;
        ScannedAtUtc = nowUtc;
        RaiseQuarantined(FileQuarantineKind.BlockedByPolicy, report, correlationId);
        return Result.Success();
    }

    public Result SoftDelete(DateTime nowUtc, TimeSpan retention, Guid? deletedBatchId = null)
    {
        if (IsLegalHeld)
            return Result.Failure(FileErrors.LegalHold);
        if (Status == FileStatus.SoftDeleted)
            return Result.Failure(FileErrors.InvalidTransition);
        // Se puede mandar a la papelera cualquier estado (no solo Available): un bloqueado
        // (Infected/BlockedByPolicy/ScanFailed) o uno a medio procesar también hay que poder
        // limpiarlos. Se recuerda el estado previo para restaurarlo tal cual.
        StatusBeforeSoftDelete = Status;
        Status = FileStatus.SoftDeleted;
        SoftDeletedAtUtc = nowUtc;
        SoftDeleteExpiresAtUtc = nowUtc.Add(retention);
        // Batch != null cuando cae junto con su carpeta (para restaurar/agrupar en la papelera).
        DeletedBatchId = deletedBatchId;
        return Result.Success();
    }

    /// <summary>Fase L1.2 — bloquea purge/hard-delete. Idempotente: fallar si ya esta held evita ocultar un segundo pedido de hold distinto (ver auditoria en el handler).</summary>
    public Result PlaceLegalHold()
    {
        if (IsLegalHeld)
            return Result.Failure(FileErrors.AlreadyLegalHeld);
        IsLegalHeld = true;
        return Result.Success();
    }

    /// <summary>Fase L1.2 — libera el hold. No revierte el Status del archivo (ej. BlockedByPolicy sigue bloqueado hasta un reinstate explicito).</summary>
    public Result LiftLegalHold()
    {
        if (!IsLegalHeld)
            return Result.Failure(FileErrors.NotLegalHeld);
        IsLegalHeld = false;
        return Result.Success();
    }

    /// <summary>
    /// Fase L1.3 — bloqueo por notificacion DMCA. Distinto de MarkBlockedByPolicy
    /// (que solo aplica durante el escaneo inicial): un takedown llega despues,
    /// contra un archivo ya Available y en uso.
    /// </summary>
    public Result BlockForTakedown(DateTime nowUtc)
    {
        if (Status != FileStatus.Available)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.BlockedByPolicy;
        ScanReport = TakedownReport;
        ScannedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Fase L1.3 — revierte BlockForTakedown cuando el equipo legal reinstala el archivo.</summary>
    public Result ReinstateFromTakedown(DateTime nowUtc)
    {
        if (Status != FileStatus.BlockedByPolicy)
            return Result.Failure(FileErrors.InvalidTransition);
        Status = FileStatus.Available;
        ScanReport = "Reinstated after DMCA counter-notice resolution.";
        ScannedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Fase C2 — mueve el archivo a otra carpeta navegable (o a la raiz con null). La existencia/propiedad de la carpeta ya la valido el handler.</summary>
    public Result MoveToFolder(Guid? folderId, DateTime nowUtc)
    {
        if (Status == FileStatus.SoftDeleted)
            return Result.Failure(FileErrors.InvalidTransition);
        FolderId = folderId;
        FolderAssignedAtUtc = folderId is null ? null : nowUtc;
        return Result.Success();
    }

    /// <summary>
    /// Migracion: re-asigna el dueno logico (OwnerType/OwnerId) sin tocar el objeto fisico en MinIO
    /// (la ObjectKey ya apunta al binario y la descarga la usa tal cual). Reset del FolderId para que
    /// el archivo se re-archive en la carpeta de sistema del NUEVO dueno. No aplica a la papelera.
    /// </summary>
    public Result ReassignOwner(OwnerType ownerType, Guid? ownerId, DateTime nowUtc)
    {
        if (Status == FileStatus.SoftDeleted)
            return Result.Failure(FileErrors.InvalidTransition);
        if (ownerType != OwnerType.Tenant && ownerId is null)
            return Result.Failure(FileErrors.OwnerRequired);

        OwnerType = ownerType;
        OwnerId = ownerId;
        FolderId = null;
        FolderAssignedAtUtc = null;
        if (ownerType == OwnerType.Customer)
            RelatedCustomerId = ownerId;
        return Result.Success();
    }

    /// <summary>Anota el servicio que guardó el archivo, si nadie lo declaró antes.</summary>
    public void RecordSavingService(string? service)
    {
        var trimmed = service?.Trim();
        if (SourceService is not null || string.IsNullOrEmpty(trimmed))
            return;
        SourceService =
            trimmed.Length <= FileSourceDeclaration.ServiceMaxLength
                ? trimmed
                : trimmed[..FileSourceDeclaration.ServiceMaxLength];
    }

    /// <summary>
    /// Guarda el recurso de origen que declara su servicio dueño. Idempotente; ignora declaraciones viejas.
    /// El valor dice si cambió algo.
    /// </summary>
    public Result<bool> DeclareSource(FileSourceDeclaration declaration, DateTime declaredAtUtc)
    {
        if (SourceDeclaredAtUtc is { } applied && applied > declaredAtUtc)
            return Result.Success(false);

        // Un archivo de cliente nunca cambia de cliente por una declaración.
        var relatedCustomerId = OwnerType == OwnerType.Customer ? OwnerId : declaration.RelatedCustomerId;
        // La misma declaración ya guardada no se reescribe.
        if (
            SourceDeclaredAtUtc is not null
            && SourceService == declaration.Service
            && SourceResourceType == declaration.ResourceType
            && SourceResourceId == declaration.ResourceId
            && SourceRole == declaration.Role
            && RelatedCustomerId == relatedCustomerId
        )
            return Result.Success(false);

        SourceService = declaration.Service;
        SourceResourceType = declaration.ResourceType;
        SourceResourceId = declaration.ResourceId;
        SourceRole = declaration.Role;
        SourceDeclaredAtUtc = declaredAtUtc;
        RelatedCustomerId = relatedCustomerId;
        return Result.Success(true);
    }

    /// <summary>
    /// Recupera el archivo desde la papelera (Fase C1). No toca la cuota: mientras
    /// estuvo en la papelera el objeto fisico en MinIO nunca se borro, asi que
    /// UsedBytes nunca se libero — restaurar solo revierte el estado.
    /// </summary>
    public Result Restore()
    {
        if (Status != FileStatus.SoftDeleted)
            return Result.Failure(FileErrors.InvalidTransition);
        // Vuelve al estado previo al borrado (un infectado NO debe reaparecer como Available).
        Status = StatusBeforeSoftDelete ?? FileStatus.Available;
        StatusBeforeSoftDelete = null;
        SoftDeletedAtUtc = null;
        SoftDeleteExpiresAtUtc = null;
        DeletedBatchId = null;
        return Result.Success();
    }

    private void RaiseBecameAvailable(string contentType, string? correlationId, Guid? portalCustomerId) =>
        AddDomainEvent(
            new FileBecameAvailableDomainEvent(
                TenantId,
                Id,
                ObjectKey,
                contentType,
                SizeBytes,
                ChecksumSha256!,
                CreatedBy,
                OwnerType.ToString(),
                OwnerId,
                FolderId,
                FolderType.ToString(),
                OriginalName,
                TaxYear,
                correlationId,
                portalCustomerId
            )
        );

    private void RaiseQuarantined(FileQuarantineKind kind, string reason, string? correlationId) =>
        AddDomainEvent(
            new FileQuarantinedDomainEvent(
                TenantId,
                Id,
                kind,
                ObjectKey,
                reason,
                CreatedBy,
                OwnerType.ToString(),
                OwnerId,
                FolderType.ToString(),
                correlationId
            )
        );

    private void RaiseScanFailed(string reason, string? correlationId) =>
        AddDomainEvent(
            new FileScanFailedDomainEvent(
                TenantId,
                Id,
                ObjectKey,
                reason,
                CreatedBy,
                OwnerType.ToString(),
                OwnerId,
                FolderType.ToString(),
                correlationId
            )
        );
}
