namespace TaxVision.Signature.Application.Abstractions;

/// <summary>Documento sellado de una solicitud completada, listo para el ZIP de salida.</summary>
public sealed record SealedDocumentExportRow(
    Guid RequestId,
    string RequestReference,
    string RequestTitle,
    Guid DocumentId,
    int DocumentOrder,
    string DocumentTitle,
    Guid SealedFileId,
    DateTime CompletedAtUtc
);

/// <summary>
/// Lectura de solo lectura de los documentos sellados de solicitudes completadas en [fromUtc, toUtc) de una oficina.
/// Ordenada por fecha de finalización; devuelve como máximo <c>take</c> filas.
/// </summary>
public interface ISealedDocumentsExportReader
{
    Task<IReadOnlyList<SealedDocumentExportRow>> ListAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        int take,
        CancellationToken ct
    );
}
