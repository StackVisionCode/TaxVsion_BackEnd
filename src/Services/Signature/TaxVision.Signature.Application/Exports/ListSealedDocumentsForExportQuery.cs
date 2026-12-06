using System.Globalization;
using System.Text;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;

namespace TaxVision.Signature.Application.Exports;

/// <summary>Documentos sellados de solicitudes completadas en [FromUtc, ToUtc). El tenant sale del token.</summary>
public sealed record ListSealedDocumentsForExportQuery(Guid TenantId, DateTime FromUtc, DateTime ToUtc);

/// <summary>Un PDF del ZIP: <see cref="EntryName"/> no lleva datos del firmante.</summary>
public sealed record SealedDocumentForExport(
    Guid RequestId,
    string RequestReference,
    string RequestTitle,
    string DocumentTitle,
    Guid SealedFileId,
    DateTime CompletedAtUtc,
    string EntryName
);

public sealed record SealedDocumentsExport(
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<SealedDocumentForExport> Documents
)
{
    public IReadOnlyList<Guid> RequestIds => Documents.Select(document => document.RequestId).Distinct().ToList();
}

public static class SignedDocumentsExportLimits
{
    public const int MaxRangeMonths = 12;
    public const int MaxDocuments = 2000;
}

public static class SignedDocumentsExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        $"An export covers at most {SignedDocumentsExportLimits.MaxRangeMonths} months and "
            + $"{SignedDocumentsExportLimits.MaxDocuments:N0} documents. Choose a shorter date range."
    );

    public static readonly Error InvalidRange = new(
        "Export.InvalidRange",
        "The start date must be earlier than the end date."
    );
}

public static class ListSealedDocumentsForExportHandler
{
    public static async Task<Result<SealedDocumentsExport>> Handle(
        ListSealedDocumentsForExportQuery query,
        ISealedDocumentsExportReader reader,
        CancellationToken ct
    )
    {
        var fromUtc = AsUtc(query.FromUtc);
        var toUtc = AsUtc(query.ToUtc);
        if (fromUtc >= toUtc)
            return Result.Failure<SealedDocumentsExport>(SignedDocumentsExportErrors.InvalidRange);
        if (toUtc > fromUtc.AddMonths(SignedDocumentsExportLimits.MaxRangeMonths))
            return Result.Failure<SealedDocumentsExport>(SignedDocumentsExportErrors.TooLarge);

        // Una fila de más basta para saber que se pasó del tope sin leer el resto.
        var rows = await reader.ListAsync(
            query.TenantId,
            fromUtc,
            toUtc,
            SignedDocumentsExportLimits.MaxDocuments + 1,
            ct
        );
        if (rows.Count > SignedDocumentsExportLimits.MaxDocuments)
            return Result.Failure<SealedDocumentsExport>(SignedDocumentsExportErrors.TooLarge);

        var documents = rows.GroupBy(row => row.RequestId)
            .SelectMany(request =>
                request
                    .OrderBy(row => row.DocumentOrder)
                    .Select(
                        (row, index) =>
                            new SealedDocumentForExport(
                                row.RequestId,
                                row.RequestReference,
                                row.RequestTitle,
                                row.DocumentTitle,
                                row.SealedFileId,
                                row.CompletedAtUtc,
                                EntryName(row, index + 1)
                            )
                    )
            )
            .ToList();
        return Result.Success(new SealedDocumentsExport(fromUtc, toUtc, documents));
    }

    // Fecha, id público y posición: único en el ZIP y sin nombres de firmantes ni títulos libres.
    private static string EntryName(SealedDocumentExportRow row, int position) =>
        Sanitize(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{row.CompletedAtUtc:yyyy-MM-dd}_{row.RequestReference}_{position:00}.pdf"
            )
        );

    private static string Sanitize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' ? character : '_');
        return builder.ToString();
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
