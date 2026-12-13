using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Files.SignedDocuments;

/// <summary>Plazo y legal hold de las solicitudes de Firmas que CloudStorage guarda (PB-11).</summary>
public interface ISignatureRequestRetentionRepository
{
    Task<SignatureRequestRetention?> GetAsync(Guid tenantId, Guid signatureRequestId, CancellationToken ct);

    void Add(SignatureRequestRetention retention);

    void Remove(SignatureRequestRetention retention);

    /// <summary>
    /// CP-16: archivos de la solicitud (por su origen declarado) y sus imágenes de firma, con seguimiento.
    /// Las imágenes solo cuentan si son de Firmas, para no tocar un archivo ajeno.
    /// </summary>
    Task<IReadOnlyList<FileObject>> ListFilesForPurgeAsync(
        Guid tenantId,
        Guid signatureRequestId,
        IReadOnlyCollection<Guid> signatureImageFileIds,
        CancellationToken ct
    );
}

/// <summary>
/// PB-11: el PDF firmado y el acta (como los marca <see cref="FileSourceCatalog"/>) no se borran desde la
/// biblioteca mientras su solicitud esté en plazo o bajo legal hold. Sin dato de Firmas no se borra.
/// </summary>
public static class SignedDocumentGuard
{
    public const string SignatureRequestResource = "signature_request";

    private static readonly HashSet<string> SignedRoles = new(StringComparer.Ordinal)
    {
        "sealed",
        "certificate",
        "sealed_master",
        "certificate_master",
    };

    public static bool IsSignedOutput(FileObject file) =>
        file.SourceResourceType == SignatureRequestResource
        && file.SourceResourceId is not null
        && file.SourceRole is { } role
        && SignedRoles.Contains(role);

    /// <summary>El motivo si alguno no se puede borrar (el legal hold antes que el plazo), o null.</summary>
    public static async Task<Error?> CheckAsync(
        IEnumerable<FileObject> files,
        ISignatureRequestRetentionRepository retentions,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        Error? blocked = null;
        var requests = files
            .Where(IsSignedOutput)
            .Select(file => (file.TenantId, RequestId: file.SourceResourceId!.Value))
            .Distinct();
        foreach (var (tenantId, requestId) in requests)
        {
            var retention = await retentions.GetAsync(tenantId, requestId, ct);
            var error = retention is null ? FileErrors.SignatureRetention : retention.BlocksDeletion(nowUtc);
            if (error == FileErrors.SignatureLegalHold)
                return error;
            blocked ??= error;
        }
        return blocked;
    }
}
