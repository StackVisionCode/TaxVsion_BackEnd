using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.StorageSpace;

/// <param name="MissingBytes">Cuánto falta para que quepa; 0 si se apartó.</param>
public sealed record StorageSpaceAnswer(bool Granted, long MissingBytes, bool IsSuspended);

/// <summary>Aparta espacio de la oficina en CloudStorage, que es quien lleva la cuenta.</summary>
public interface ISignatureStorageSpaceClient
{
    /// <summary>Null si CloudStorage no contestó o rechazó el pedido: la firma no depende de que esté arriba.</summary>
    Task<StorageSpaceAnswer?> ReserveAsync(Guid tenantId, Guid reservationId, long bytes, CancellationToken ct);
}

/// <summary>
/// Espacio para lo que va a producir una solicitud (sellados, certificados, firmas dibujadas y copias del portal). Se
/// aparta antes de enviar, con el id de la solicitud, y se libera al terminar.
/// </summary>
public sealed class SignatureStorageReservation(ISignatureStorageSpaceClient space, IFileMetadataRefRepository files)
{
    /// <param name="manual">
    /// false en un envío automático: aparta si puede pero no se detiene, porque nadie vería el error; lo firmado queda
    /// en espera si al final no cabe.
    /// </param>
    public async Task<Result> HoldAsync(SignatureRequest request, bool manual, CancellationToken ct)
    {
        var answer = await space.ReserveAsync(request.TenantId, request.Id, await EstimateAsync(request, ct), ct);
        if (answer is null or { Granted: true } || !manual)
            return Result.Success();
        return Result.Failure(
            answer.IsSuspended ? StorageSpaceErrors.Suspended : StorageSpaceErrors.Insufficient(answer.MissingBytes)
        );
    }

    public static StorageReservationConfirmedIntegrationEvent Confirmed(
        SignatureRequest request,
        string correlationId
    ) =>
        new()
        {
            TenantId = request.TenantId,
            CorrelationId = correlationId,
            ReservationId = request.Id,
        };

    public static StorageReservationReleasedIntegrationEvent Released(SignatureRequest request, string correlationId) =>
        new()
        {
            TenantId = request.TenantId,
            CorrelationId = correlationId,
            ReservationId = request.Id,
        };

    private async Task<long> EstimateAsync(SignatureRequest request, CancellationToken ct)
    {
        var sizes = new Dictionary<Guid, long>();
        foreach (var document in request.Documents)
        {
            var file = await files.GetByFileIdAsync(request.TenantId, document.OriginalFileId, ct);
            sizes[document.Id] = file?.SizeBytes ?? 0;
        }
        return SignatureStorageEstimate.For(request, sizes);
    }
}

/// <summary>Cuánto ocupará lo que produce una solicitud. Es una estimación: lo que se pase queda protegido por la espera.</summary>
public static class SignatureStorageEstimate
{
    private const long Kilobyte = 1024;

    /// <summary>Lo que el sellado suma al PDF: firmas, pie, PAdES y evidencias.</summary>
    public const long SealingOverheadBytes = 256 * Kilobyte;
    public const long CertificateBytes = 256 * Kilobyte;
    public const long SignatureImageBytes = 128 * Kilobyte;

    /// <param name="originalSizes">Tamaño de cada original, por id de documento.</param>
    public static long For(SignatureRequest request, IReadOnlyDictionary<Guid, long> originalSizes)
    {
        var perDocument =
            request.GenerateCertificate && request.CertificateGenerationMode == CertificateGenerationMode.PerDocument
                ? CertificateBytes
                : 0;
        var perRequest = request.GenerateCertificate && perDocument == 0 ? CertificateBytes : 0;

        var customers = CustomersOf(request.Signers);
        // Con un solo cliente el original ya es suyo: las copias del portal son para varios.
        var copied = customers > 1;

        var total = request.Signers.Count * SignatureImageBytes + perRequest * (copied ? 1 + customers : 1);
        foreach (var document in request.Documents)
        {
            var readers = copied
                ? CustomersOf(request.Signers.Where(signer => signer.Fields.Any(f => f.DocumentId == document.Id)))
                : 0;
            var result = originalSizes.GetValueOrDefault(document.Id) + SealingOverheadBytes + perDocument;
            total += result * (1 + readers);
        }
        return total;
    }

    private static int CustomersOf(IEnumerable<Signer> signers) =>
        signers.Select(signer => signer.MappedCustomerId).Where(id => id is not null).Distinct().Count();
}

public static class StorageSpaceErrors
{
    public const string InsufficientCode = "StorageQuota.InsufficientForOperation";

    private const long Megabyte = 1024 * 1024;

    public static readonly Error Suspended = new(
        "StorageQuota.Suspended",
        "Your office storage is suspended, so the signed documents could not be saved."
    );

    /// <summary>El CRM arma el texto con <c>missingMb</c>.</summary>
    public static Error Insufficient(long missingBytes)
    {
        var missingMb = (missingBytes + Megabyte - 1) / Megabyte;
        return new Error(
            InsufficientCode,
            $"Your office does not have enough storage for the signed documents. Free up or add at least {missingMb} MB and try again."
        ).WithParams(("missingMb", missingMb));
    }
}
