using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.FileTypes;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Domain.Quotas;

public sealed class TenantStorageLimit : TenantEntity
{
    private TenantStorageLimit() { }

    public string PlanCode { get; private set; } = string.Empty;
    public long MaxBytes { get; private set; }
    public long UsedBytes { get; private set; }
    public long ReservedBytes { get; private set; }

    public long AvailableBytes => Math.Max(0, MaxBytes - UsedBytes - ReservedBytes);

    /// <summary>Cuánto falta para que quepan <paramref name="bytes"/>, contando lo que la oficina ya esté pasada.</summary>
    public long MissingFor(long bytes) => Math.Max(0, UsedBytes + ReservedBytes + bytes - MaxBytes);

    /// <summary>Tamaño por archivo que vende el plan (<c>storage.max_file_bytes</c>).</summary>
    public long MaxFileSizeBytes { get; private set; }

    /// <summary>Grupos de tipos de archivo que vende el plan (<c>storage.file_type_groups</c>), separados por coma.</summary>
    public string PlanFileTypeGroups { get; private set; } = PlatformFileAllowanceFallback.FileTypeGroups;

    /// <summary>La oficina restringe lo que suben sus clientes desde el portal: grupos (null = los del plan).</summary>
    public string? PortalFileTypeGroups { get; private set; }

    /// <summary>La oficina restringe el tamaño de lo que suben sus clientes (null = el de la carpeta/plan).</summary>
    public long? PortalMaxFileBytes { get; private set; }

    public bool IsSuspended { get; private set; }

    /// <summary>Destino activo para archivos del tenant. CRM mantiene MinIO como destino predeterminado.</summary>
    public string StorageProvider { get; private set; } = "internal";

    /// <summary>SP-06: apagado en las oficinas nuevas; el administrador lo enciende en Settings.</summary>
    public bool AllowPublicShareLinks { get; private set; }

    /// <summary>Link externo sin email (ShareVisibility.ExternalLink). SP-06: apagado en las oficinas nuevas.</summary>
    public bool AllowLinkOnlyExternalShares { get; private set; }

    /// <summary>SP-06: los enlaces sin email siempre llevan contraseña; ya no es una opción de la oficina.</summary>
    public bool RequirePasswordOnLinkShares { get; private set; } = true;

    /// <summary>Tope de vida (días) de un enlace externo (público, solo-link o a destinatarios externos).</summary>
    public int MaxShareLifetimeDays { get; private set; } = 30;

    /// <summary>Vida (días) de un enlace cuando quien lo crea no elige fecha.</summary>
    public int DefaultShareLifetimeDays { get; private set; } = 7;

    /// <summary>Largo mínimo de la contraseña de un enlace (cuando se pone una).</summary>
    public int MinSharePasswordLength { get; private set; } = 8;

    /// <summary>Intentos de contraseña fallidos antes de bloquear el enlace un rato (anti fuerza bruta).</summary>
    public int MaxSharePasswordAttempts { get; private set; } = DefaultMaxSharePasswordAttempts;

    public const int DefaultMaxSharePasswordAttempts = 10;

    /// <summary>Tope de descargas de un enlace externo (null = sin tope); también es el valor si no se elige uno.</summary>
    public int? MaxShareDownloads { get; private set; }

    /// <summary>Última revisión de entitlements aplicada; una igual o anterior llega tarde y se ignora.</summary>
    public long? LastEntitlementsRevision { get; private set; }

    /// <summary>Último nivel de uso avisado (<see cref="StorageUsageLevel"/>); 0 = ninguno.</summary>
    public int LastUsageAlertLevel { get; private set; }

    /// <summary>Último aviso de archivos en espera; null = no hay ninguno avisado.</summary>
    public DateTime? HeldFilesNotifiedAtUtc { get; private set; }

    /// <summary>Archivos en espera que ya se guardaron desde que se avisó.</summary>
    public long HeldFilesSavedSinceNotice { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static TenantStorageLimit Create(
        Guid tenantId,
        string planCode,
        long maxBytes,
        long maxFileSizeBytes,
        string? fileTypeGroups = null
    )
    {
        var limit = new TenantStorageLimit
        {
            Id = tenantId,
            PlanCode = planCode,
            MaxBytes = maxBytes,
            MaxFileSizeBytes = maxFileSizeBytes,
            PlanFileTypeGroups = fileTypeGroups ?? PlatformFileAllowanceFallback.FileTypeGroups,
            AllowPublicShareLinks = false,
            AllowLinkOnlyExternalShares = false,
            RequirePasswordOnLinkShares = true,
            MaxShareLifetimeDays = 30,
        };
        limit.SetTenant(tenantId);
        return limit;
    }

    /// <summary>
    /// Solo cuota del tenant. El tope por archivo no se chequea acá: lo resuelve IUploadPolicyResolver
    /// (carpeta, plan y excepciones en BD) antes de reservar.
    /// </summary>
    /// <param name="bytes">Tamaño del archivo o de la reserva.</param>
    /// <param name="alreadyReserved">
    /// Parte que ya estaba apartada para este archivo. Solo el resto necesita espacio libre: lo apartado se respeta
    /// aunque la oficina haya bajado de plan.
    /// </param>
    public Result Reserve(long bytes, long alreadyReserved = 0)
    {
        if (IsSuspended)
            return Result.Failure(QuotaErrors.Suspended);
        if (bytes <= 0)
            return Result.Failure(QuotaErrors.FileTooLarge);
        var extra = bytes - Math.Min(bytes, alreadyReserved);
        if (extra > 0 && UsedBytes + ReservedBytes + extra > MaxBytes)
            return Result.Failure(QuotaErrors.Exceeded);
        ReservedBytes += extra;
        return Result.Success();
    }

    public void Commit(long bytes)
    {
        ReservedBytes = Math.Max(0, ReservedBytes - bytes);
        UsedBytes += bytes;
    }

    public void Release(long bytes) => ReservedBytes = Math.Max(0, ReservedBytes - bytes);

    /// <summary>
    /// Libera cuota comprometida (Fase C1): solo se llama al purgar definitivamente
    /// un archivo (borrado permanente de MinIO + registro), nunca al soft-delete —
    /// mientras el archivo esta en la papelera el objeto fisico sigue ocupando
    /// espacio real y por eso sigue contando contra UsedBytes.
    /// </summary>
    public void ReleaseUsed(long bytes) => UsedBytes = Math.Max(0, UsedBytes - bytes);

    /// <summary>Reposición de CST-5: fija valores absolutos calculados desde Files (idempotente).</summary>
    public Result Recalculate(long usedBytes, long reservedBytes)
    {
        if (usedBytes < 0 || reservedBytes < 0)
            return Result.Failure(QuotaErrors.InvalidRecalculation);
        UsedBytes = usedBytes;
        ReservedBytes = reservedBytes;
        return Result.Success();
    }

    public void ApplyPlan(string planCode, long maxBytes, long maxFileSizeBytes, string? fileTypeGroups = null)
    {
        PlanCode = planCode;
        MaxBytes = maxBytes;
        MaxFileSizeBytes = maxFileSizeBytes;
        PlanFileTypeGroups = fileTypeGroups ?? PlatformFileAllowanceFallback.FileTypeGroups;
        IsSuspended = false;
    }

    public void ApplyEntitlements(
        long revision,
        string planCode,
        long maxBytes,
        long maxFileSizeBytes,
        string? fileTypeGroups,
        bool isSuspended
    )
    {
        if (revision <= LastEntitlementsRevision)
            return;

        ApplyPlan(planCode, maxBytes, maxFileSizeBytes, fileTypeGroups);
        if (isSuspended)
            Suspend();
        LastEntitlementsRevision = revision;
    }

    /// <summary>Nivel que hay que avisar ahora, o null. Avisa una vez por nivel y se rearma al bajar.</summary>
    public int? ReviewUsageLevel()
    {
        if (IsSuspended || MaxBytes <= 0)
            return null;

        var occupied = UsedBytes + ReservedBytes;
        var level = StorageUsageLevel.Of(occupied, MaxBytes);
        if (level > LastUsageAlertLevel)
        {
            LastUsageAlertLevel = level;
            return level;
        }
        if (occupied * 100 < MaxBytes * (LastUsageAlertLevel - StorageUsageLevel.RearmPoints))
            LastUsageAlertLevel = level;
        return null;
    }

    /// <summary>Los archivos en espera se avisan juntos, como mucho una vez en este plazo.</summary>
    public static readonly TimeSpan HeldFilesNoticeInterval = TimeSpan.FromHours(1);

    /// <summary>Suspendida no se avisa: la causa es la suscripción, no el espacio.</summary>
    public bool CanAnnounceHeldFiles(DateTime nowUtc) =>
        !IsSuspended && !(HeldFilesNotifiedAtUtc > nowUtc - HeldFilesNoticeInterval);

    public void MarkHeldFilesAnnounced(DateTime nowUtc) => HeldFilesNotifiedAtUtc = nowUtc;

    public void CountHeldFileSaved()
    {
        if (HeldFilesNotifiedAtUtc is not null)
            HeldFilesSavedSinceNotice++;
    }

    /// <summary>Ya no queda nada en espera: cierra el aviso y devuelve cuántos se guardaron.</summary>
    public long CloseHeldFilesNotice()
    {
        var saved = HeldFilesSavedSinceNotice;
        HeldFilesNotifiedAtUtc = null;
        HeldFilesSavedSinceNotice = 0;
        return saved;
    }

    public PlanFileAllowance PlanAllowance() =>
        new(PlatformFileAllowanceFallback.ParseGroups(PlanFileTypeGroups), MaxFileSizeBytes);

    public PortalUploadRestriction PortalRestriction() =>
        new(
            PortalFileTypeGroups is null ? null : PlatformFileAllowanceFallback.ParseGroups(PortalFileTypeGroups),
            PortalMaxFileBytes
        );

    /// <summary>
    /// La oficina acota lo que suben sus clientes. Solo restringe: los grupos deben estar entre los del plan
    /// (los demás no podrían subirse igual) y el tamaño, si se da, es de al menos 1 MB.
    /// </summary>
    public Result SetPortalUploadRestriction(IReadOnlyCollection<string>? fileTypeGroups, long? maxFileBytes)
    {
        if (maxFileBytes is < MinPortalMaxFileBytes)
            return Result.Failure(QuotaErrors.InvalidPortalUploadRestriction);

        if (fileTypeGroups is null)
        {
            PortalFileTypeGroups = null;
        }
        else
        {
            var planGroups = PlatformFileAllowanceFallback.ParseGroups(PlanFileTypeGroups);
            var groups = fileTypeGroups.Select(group => group.Trim().ToLowerInvariant()).Distinct().ToList();
            if (groups.Count == 0 || groups.Any(group => !planGroups.Contains(group)))
                return Result.Failure(QuotaErrors.InvalidPortalUploadRestriction);
            PortalFileTypeGroups = string.Join(',', groups);
        }

        PortalMaxFileBytes = maxFileBytes;
        return Result.Success();
    }

    public const long MinPortalMaxFileBytes = 1L * 1024 * 1024;

    public void Suspend() => IsSuspended = true;

    public void EnablePublicSharing() => AllowPublicShareLinks = true;

    public void DisablePublicSharing() => AllowPublicShareLinks = false;

    /// <summary>Solo se permite activar proveedores externos tras registrar una conexión válida.</summary>
    public void SetStorageProvider(string provider) => StorageProvider = provider;

    public const int MaxShareLifetimeCeilingDays = 3650;

    /// <summary>
    /// Reglas de compartir de la oficina. Vida por defecto dentro de la máxima; contraseña de 4 a 64; de 3 a 50
    /// intentos antes de bloquear. Aplican a los enlaces externos (público, solo-link, destinatarios externos).
    /// </summary>
    public Result SetSharingPolicy(
        bool allowLinkOnlyExternalShares,
        bool requirePasswordOnLinkShares,
        int defaultLifetimeDays,
        int maxLifetimeDays,
        int minPasswordLength,
        int maxPasswordAttempts,
        int? maxDownloads
    )
    {
        if (
            maxLifetimeDays is < 1 or > MaxShareLifetimeCeilingDays
            || defaultLifetimeDays < 1
            || defaultLifetimeDays > maxLifetimeDays
        )
            return Result.Failure(QuotaErrors.InvalidSharingPolicy);
        if (minPasswordLength is < 4 or > 64 || maxPasswordAttempts is < 3 or > 50 || maxDownloads is < 1 or > 100_000)
            return Result.Failure(QuotaErrors.InvalidSharingPolicy);

        AllowLinkOnlyExternalShares = allowLinkOnlyExternalShares;
        // SP-06: se ignora el valor recibido; la contraseña en enlaces sin email es obligatoria.
        _ = requirePasswordOnLinkShares;
        RequirePasswordOnLinkShares = true;
        DefaultShareLifetimeDays = defaultLifetimeDays;
        MaxShareLifetimeDays = maxLifetimeDays;
        MinSharePasswordLength = minPasswordLength;
        MaxSharePasswordAttempts = maxPasswordAttempts;
        MaxShareDownloads = maxDownloads;
        return Result.Success();
    }

    /// <summary>Contraseña puesta en cualquier enlace: largo mínimo de la oficina.</summary>
    public Result CheckSharePassword(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length < MinSharePasswordLength
            ? Result.Failure(ShareErrors.PasswordTooShort(MinSharePasswordLength))
            : Result.Success();

    /// <summary>
    /// Reglas de la oficina para un enlace externo nuevo: contraseña obligatoria en los enlaces sin
    /// autenticación (SP-06), vida máxima y tope de descargas.
    /// </summary>
    public Result CheckNewExternalShare(
        ShareVisibility visibility,
        string? password,
        DateTime? expiresAtUtc,
        int? maxAccessCount,
        DateTime nowUtc
    )
    {
        if (visibility.IsUnauthenticatedLink() && string.IsNullOrWhiteSpace(password))
            return Result.Failure(ShareErrors.PasswordRequiredForLinkShare);
        if (MaxShareDownloads is { } cap && maxAccessCount > cap)
            return Result.Failure(ShareErrors.DownloadsExceedMax(cap));
        return CheckExternalExpiration(expiresAtUtc, nowUtc);
    }

    /// <summary>Al crear o extender un enlace externo, la fecha no puede pasar de la vida máxima de la oficina.</summary>
    public Result CheckExternalExpiration(DateTime? expiresAtUtc, DateTime nowUtc) =>
        expiresAtUtc is { } expiry && expiry > nowUtc.AddDays(MaxShareLifetimeDays)
            ? Result.Failure(ShareErrors.ShareLifetimeExceedsMax)
            : Result.Success();
}

public static class QuotaErrors
{
    /// <summary>Código del conflicto cuando dos reservas pasan el chequeo a la vez y juntas superan el tope.</summary>
    public const string ConcurrentExceededCode = "StorageQuota.Exceeded";

    public static readonly Error NotProvisioned = new(
        "StorageQuota.NotProvisioned",
        "Storage limits have not been provisioned for this tenant."
    );
    public static readonly Error Suspended = new("StorageQuota.Suspended", "Storage is suspended for this tenant.");
    public static readonly Error FileTooLarge = new(
        "StorageQuota.FileTooLarge",
        "The file exceeds the plan's per-file limit."
    );
    public static readonly Error Exceeded = new("StorageQuota.Exceeded", "The tenant storage quota would be exceeded.");

    /// <summary>Lo único que ve un cliente de la oficina: ni la cuota ni el plan de la oficina son asunto suyo.</summary>
    public static readonly Error TemporarilyUnavailable = new(
        "Storage.TemporarilyUnavailable",
        "This isn't available right now. Please contact your office."
    );

    /// <summary>Motivo del rechazo final de una grabación que esperó todo su plazo sin que hubiera espacio.</summary>
    public const string HeldFileExpiredReason = "StorageQuota.HeldFileExpired";

    public static readonly Error InvalidRecalculation = new(
        "StorageQuota.InvalidRecalculation",
        "Recalculated storage counters cannot be negative."
    );
    public static readonly Error InvalidSharingPolicy = new(
        "StorageQuota.InvalidSharingPolicy",
        "Link lifetime must be 1–3650 days (default not above the maximum), passwords 4–64 characters, 3–50 attempts and downloads 1–100000."
    );
    public static readonly Error InvalidPortalUploadRestriction = new(
        "StorageQuota.InvalidPortalUploadRestriction",
        "Client uploads can only be limited to file types your plan includes, and to at least 1 MB."
    );
}
