using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;

namespace TaxVision.Signature.Application.Abstractions.Sealing;

public sealed record SignatureFileUpload(
    byte[] Content,
    string FileName,
    string ContentType,
    string OwnerType,
    Guid OwnerId,
    string FolderType,
    int? TaxYear,
    Guid ActorId,
    SignatureFileSource? Source = null,
    // Espacio que la solicitud apartó al enviarse.
    Guid? ReservationId = null
);

/// <summary>Recurso del que nace el archivo, declarado a CloudStorage para la biblioteca de archivos.</summary>
public sealed record SignatureFileSource(Guid RequestId, string Role, Guid? RelatedCustomerId)
{
    /// <summary>Valor de <c>SourceResourceType</c> de todo lo que declara Signature.</summary>
    public const string ResourceType = "signature_request";

    /// <summary>Evento con que se declara (o re-declara) este origen para un archivo ya catalogado.</summary>
    public FileSourceDeclaredIntegrationEvent ToDeclaration(Guid tenantId, Guid fileId, string correlationId) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            FileId = fileId,
            SourceService = SignatureStorage.RequestingService,
            SourceResourceType = ResourceType,
            SourceResourceId = RequestId,
            SourceRole = Role,
            RelatedCustomerId = RelatedCustomerId,
        };
}

/// <summary>Cómo se identifica Signature ante CloudStorage al pedir guardar un archivo.</summary>
public static class SignatureStorage
{
    /// <summary>Valor de <c>RequestingService</c> en SaveFileRequested; CloudStorage lo devuelve en FileSaveRejected.</summary>
    public const string RequestingService = "signature";

    /// <summary>Código de error de <c>GetFileAsync</c> cuando CloudStorage responde 404 (el archivo no está registrado).</summary>
    public const string FileNotFoundCode = "Signature.Storage.FileNotFound";

    /// <summary>Fallo que puede mejorar reintentando: red, timeout, 5xx/408/429 o token M2M ausente.</summary>
    public const string TransientCode = "Signature.Storage.Transient";

    public static bool IsTransient(Error error) => error.Code == TransientCode;
}

/// <summary>
/// Metadata mínima de un file en CloudStorage; la proyección local se puede regenerar desde esto
/// cuando el bus (FileAvailable) la dejó stale.
/// </summary>
public sealed record SignatureFileMetadata(
    Guid Id,
    string Status,
    string? ChecksumSha256,
    string? ContentType,
    long SizeBytes,
    string? ObjectKey,
    // P-18: owner/carpeta reales en CloudStorage, para validar que la copia a firmar es Signature/Signatures.
    string? OwnerType = null,
    string? FolderType = null
);

/// <summary>
/// Cliente del microservicio CloudStorage acotado a lo que necesita el sealing worker:
/// descargar el PDF original por FileId y subir el sellado + certificate como archivos
/// nuevos. No expone flujos ajenos al sealing (search, quotas, etc.).
///
/// <para>
/// Fase D0/D1 — DownloadAsync sigue via HTTP+M2M (fuera del scope de D1, ver
/// project_cloudstorage_hardening_plan.md): el token lo toma
/// <see cref="ISignatureServiceTokenAcquirer"/>, igual que Notification. StageAsync en
/// cambio ya no llama a CloudStorage por HTTP — sube el objeto directo a MinIO con
/// credenciales propias (IAM scoped) y devuelve SaveFileRequestedIntegrationEvent; el
/// TenantId se pasa explícito porque este cliente se llama desde un consumer background
/// sin request context.
/// </para>
/// </summary>
public interface ISignatureCloudStorageClient
{
    /// <summary>Descarga los bytes del PDF original.</summary>
    Task<Result<byte[]>> DownloadAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// SIG-6: deja el archivo en MinIO y devuelve el <c>SaveFileRequested</c> sin publicarlo. Quien llama lo publica
    /// por su outbox, en la transacción que registra el <c>FileId</c>. Si espera el escaneo sin confirmar, lo pide con
    /// <c>RequestPartialCopyScanCommand</c>.
    /// </summary>
    Task<Result<SaveFileRequestedIntegrationEvent>> StageAsync(
        Guid tenantId,
        SignatureFileUpload upload,
        CancellationToken ct = default
    );

    /// <summary>
    /// URL firmada de corta vida (adjunto) para que el navegador del firmante baje un archivo de su entrega.
    /// Signature la pide con su token M2M en el momento de abrir el enlace; no crea ningún share.
    /// </summary>
    Task<Result<Uri>> GetDownloadUrlAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// Copia en servidor (sin bajar bytes) de un archivo final a la carpeta "Signed Documents" del portal de
    /// un cliente (owner Customer, FolderType Signatures). CloudStorage la escanea como cualquier archivo y la
    /// declara con <paramref name="source"/>.
    /// </summary>
    Task<Result<Guid>> CopyToCustomerAsync(
        Guid tenantId,
        Guid sourceFileId,
        Guid customerId,
        int taxYear,
        SignatureFileSource source,
        CancellationToken ct = default
    );

    /// <summary>
    /// GET /storage/files/{id}: fuente autoritaria del estado real del file. Se usa como fallback
    /// cuando la proyección local está vacía o stale — p.ej. tras un restart de Signature se perdió
    /// un <c>FileAvailable</c>, o la proyección quedó <c>Deleted</c> por un evento ruidoso.
    /// </summary>
    Task<Result<SignatureFileMetadata>> GetFileAsync(Guid tenantId, Guid fileId, CancellationToken ct = default);
}
