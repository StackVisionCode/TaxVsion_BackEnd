using BuildingBlocks.Domain;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Domain.Quotas;

/// <summary>
/// Resultado de un proceso que no cupo en la cuota: sus bytes esperan en el bucket de espera y se guardan con el
/// mismo <c>Id</c> cuando haya espacio. No cuenta en la cuota ni aparece en los listados.
/// </summary>
public sealed class HeldFile : TenantEntity
{
    private HeldFile() { }

    public string RequestingService { get; private set; } = string.Empty;
    public OwnerType OwnerType { get; private set; }
    public Guid? OwnerId { get; private set; }
    public FolderType FolderType { get; private set; }
    public string OriginalName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string ObjectKey { get; private set; } = string.Empty;

    /// <summary>El pedido de guardado original, para repetirlo igual.</summary>
    public string RequestJson { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public int Priority { get; private set; }
    public DateTime HeldAtUtc { get; private set; }

    /// <summary>Espacio que ya tenía apartado su operación: sigue contado como reservado y lo usa al guardarse.</summary>
    public long ReservedBytes { get; private set; }

    /// <summary>Null = espera mientras exista la oficina.</summary>
    public DateTime? ExpiresAtUtc { get; private set; }

    /// <summary>Cuándo se avisó a la oficina de que está en espera.</summary>
    public DateTime? NotifiedAtUtc { get; private set; }

    /// <summary>Cuándo se avisó a la oficina de que se va a borrar.</summary>
    public DateTime? ExpiryNotifiedAtUtc { get; private set; }

    /// <summary>Con cuánta antelación se avisa del borrado.</summary>
    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(7);

    /// <summary>Tiempo mínimo entre el aviso y el borrado.</summary>
    public static readonly TimeSpan MinExpiryWarning = TimeSpan.FromDays(1);

    public static HeldFile Create(
        Guid tenantId,
        Guid fileId,
        string requestingService,
        OwnerType ownerType,
        Guid? ownerId,
        FolderType folderType,
        string originalName,
        string contentType,
        long sizeBytes,
        string requestJson,
        string reason,
        DateTime nowUtc,
        DateTime? expiresAtUtc
    )
    {
        var held = new HeldFile
        {
            Id = fileId,
            RequestingService = requestingService,
            OwnerType = ownerType,
            OwnerId = ownerId,
            FolderType = folderType,
            OriginalName = originalName,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            ObjectKey = ObjectKeyOf(tenantId, fileId),
            RequestJson = requestJson,
            Reason = reason,
            Priority = HeldFilePolicy.PriorityOf(requestingService, folderType),
            HeldAtUtc = nowUtc,
            ExpiresAtUtc = expiresAtUtc,
        };
        held.SetTenant(tenantId);
        return held;
    }

    public void KeepReservation(long bytes) => ReservedBytes = bytes;

    public void MarkNotified(DateTime nowUtc) => NotifiedAtUtc = nowUtc;

    public void MarkExpiryNotified(DateTime nowUtc) => ExpiryNotifiedAtUtc = nowUtc;

    /// <summary>Cuándo se borra de verdad: nunca sin haber avisado antes.</summary>
    public DateTime? DeletesAtUtc(DateTime notifiedAtUtc) =>
        ExpiresAtUtc is not { } expires ? null
        : expires > notifiedAtUtc + MinExpiryWarning ? expires
        : notifiedAtUtc + MinExpiryWarning;

    public bool CanExpire(DateTime nowUtc) => ExpiryNotifiedAtUtc is { } notified && DeletesAtUtc(notified) <= nowUtc;

    public static string ObjectKeyOf(Guid tenantId, Guid fileId) => $"tenants/{tenantId:N}/{fileId:N}";
}

/// <summary>
/// Qué se guarda en espera: lo que nadie puede volver a subir. Fotos, logos, plantillas, importaciones y adjuntos de
/// correo se siguen rechazando, porque su dueño conserva el original.
/// </summary>
public static class HeldFilePolicy
{
    public const string Signature = "signature";
    private const string Documents = "documents";

    public static bool IsProtected(string requestingService, FolderType folderType) =>
        requestingService is Signature or Documents || IsRecording(folderType);

    /// <summary>Grabaciones, pistas y transcripciones: con plazo y tope por oficina.</summary>
    public static bool IsRecording(FolderType folderType) =>
        folderType is FolderType.Recordings or FolderType.RecordingTracks or FolderType.Transcripts;

    /// <summary>Menor primero. Las pistas van antes que el video: la transcripción las necesita.</summary>
    public static int PriorityOf(string requestingService, FolderType folderType) =>
        folderType switch
        {
            FolderType.Transcripts => 2,
            FolderType.RecordingTracks => 3,
            FolderType.Recordings => 4,
            _ => requestingService == Signature ? 0 : 1,
        };
}
