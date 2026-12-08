using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Requests;

/// <summary>En qué punto están los documentos finales de una solicitud ya firmada por todos.</summary>
public enum FinalFilesState
{
    Sealing,

    /// <summary>No caben en el almacenamiento de la oficina: se guardan solos cuando haya espacio.</summary>
    WaitingForSpace,

    /// <summary>El sellado falló y no se reintenta solo.</summary>
    Failed,
    Ready,
}

/// <summary>Calcula <see cref="FinalFilesState"/> con la proyección local de archivos.</summary>
public sealed class FinalFilesStateReader(IFileMetadataRefRepository files)
{
    /// <summary>Null si la solicitud no está completada.</summary>
    public async Task<FinalFilesState?> ReadAsync(SignatureRequest request, CancellationToken ct)
    {
        if (request.Status != SignatureRequestStatus.Completed)
            return null;
        if (request.SealingFailedAtUtc is not null)
            return FinalFilesState.Failed;

        var sealedAll = request.AllDocumentsSealed() && request.AllCertificateArtifactsGenerated();
        var finalFiles = request
            .Documents.SelectMany(document => new[] { document.SealedFileId, document.CertificateFileId })
            .Append(request.CertificateFileId);
        // Sin sellar, lo que puede esperar espacio es la firma dibujada que el sellado necesita.
        var waited = sealedAll ? finalFiles : finalFiles.Concat(request.Signers.Select(s => s.SignatureImageFileId));
        foreach (var fileId in waited.OfType<Guid>().Distinct())
            if ((await files.GetByFileIdAsync(request.TenantId, fileId, ct))?.Status == FileScanStatus.Held)
                return FinalFilesState.WaitingForSpace;

        return sealedAll ? FinalFilesState.Ready : FinalFilesState.Sealing;
    }
}
