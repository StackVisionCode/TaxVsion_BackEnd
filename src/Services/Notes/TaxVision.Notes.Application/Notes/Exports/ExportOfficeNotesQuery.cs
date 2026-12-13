using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Notes.Domain.Notes;
using static BuildingBlocks.Common.OfficeExportCells;

namespace TaxVision.Notes.Application.Notes.Exports;

/// <summary>
/// CP-08 (D-45): las notas de la oficina del token y la lista de sus adjuntos, para el TenantAdmin (también con la
/// oficina cerrada o bloqueada). Misma regla por nota que la app: una privada ajena o una borrada solo sale con
/// <c>notes.view_all</c>. Los archivos van en la exportación de archivos de la oficina.
/// </summary>
public sealed record ExportOfficeNotesQuery(
    Guid TenantId,
    Guid RequestedByUserId,
    bool CanViewAll,
    string CorrelationId
);

/// <summary>Lectura de las notas de una oficina, sin filtro de asignación.</summary>
public interface INoteOfficeExportReader
{
    Task<int> CountAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Página de notas con sus adjuntos, en orden de creación.</summary>
    Task<IReadOnlyList<Note>> ReadPageAsync(Guid tenantId, int pageIndex, int pageSize, CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, string>> CustomerNamesAsync(Guid tenantId, CancellationToken ct = default);
}

public static class OfficeNotesExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The office has more notes than one export can hold. Contact support to get the full export."
    );
}

public static class ExportOfficeNotesHandler
{
    public const int MaxNotes = 200_000;
    public const int PageSize = 500;

    public static readonly IReadOnlyList<string> NoteHeaders =
    [
        "Note ID",
        "Status",
        "Visibility",
        "Linked to",
        "Linked ID",
        "Customer",
        "Pinned",
        "Color",
        "Text",
        "HTML",
        "Author user ID",
        "Created at (UTC)",
        "Updated at (UTC)",
    ];

    public static readonly IReadOnlyList<string> AttachmentHeaders =
    [
        "Note ID",
        "File ID",
        "File name",
        "Content type",
        "Size (bytes)",
        "Status",
        "Linked at (UTC)",
    ];

    public static async Task<Result<OfficeDataExport>> Handle(
        ExportOfficeNotesQuery query,
        INoteOfficeExportReader reader,
        ILogger<ExportOfficeNotesQuery> logger,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(query.TenantId, ct);
        if (total > MaxNotes)
        {
            Audit(logger, query, "denied.too_large", total);
            return Result.Failure<OfficeDataExport>(OfficeNotesExportErrors.TooLarge);
        }

        var customers = await reader.CustomerNamesAsync(query.TenantId, ct);
        var notes = new List<IReadOnlyList<string?>>(total);
        var attachments = new List<IReadOnlyList<string?>>();
        var read = 0;
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(query.TenantId, pageIndex, PageSize, ct);
            read += page.Count;
            foreach (
                var note in page.Where(note =>
                    NoteVisibilityPolicy.CanStaffView(note, query.RequestedByUserId, query.CanViewAll)
                )
            )
            {
                notes.Add(NoteRow(note, customers));
                attachments.AddRange(
                    note.Attachments.OrderBy(attachment => attachment.LinkedAtUtc).Select(AttachmentRow)
                );
            }
            if (read > MaxNotes)
            {
                Audit(logger, query, "denied.too_large", read);
                return Result.Failure<OfficeDataExport>(OfficeNotesExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        Audit(logger, query, "granted", notes.Count);
        return Result.Success(
            new OfficeDataExport(
                "notes",
                [
                    new OfficeExportTable("notes.csv", NoteHeaders, notes),
                    new OfficeExportTable("note-attachments.csv", AttachmentHeaders, attachments),
                ]
            )
        );
    }

    private static IReadOnlyList<string?> NoteRow(Note note, IReadOnlyDictionary<Guid, string> customers) =>
        [
            note.Id.ToString(),
            note.Status.ToString(),
            note.Visibility.ToString(),
            note.Reference.TargetType == NoteTargetType.None ? null : note.Reference.TargetType.ToString(),
            Id(note.Reference.TargetId),
            Text(
                note.Reference is { TargetType: NoteTargetType.Customer, TargetId: { } customerId }
                    ? customers.GetValueOrDefault(customerId)
                    : null
            ),
            Flag(note.IsPinned),
            note.Color?.Kind.ToString(),
            Text(note.Content.PlainText ?? note.Content.PlainTextPreview),
            Text(note.Content.Html),
            Id(note.CreatedByUserId),
            Utc(note.CreatedAtUtc),
            Utc(note.UpdatedAtUtc),
        ];

    private static IReadOnlyList<string?> AttachmentRow(NoteAttachment attachment) =>
        [
            attachment.NoteId.ToString(),
            Id(attachment.CloudStorageFileId),
            Text(attachment.DisplayName),
            attachment.ContentType,
            Number(attachment.SizeBytes),
            attachment.Status.ToString(),
            Utc(attachment.LinkedAtUtc),
        ];

    // Auditoría de la descarga: quién, de qué oficina, resultado y cuántas notas; nunca el contenido.
    private static void Audit(ILogger logger, ExportOfficeNotesQuery query, string outcome, int rows) =>
        logger.LogInformation(
            "Office export {Export} by user {UserId} of tenant {TenantId}: {Outcome}, {Rows} rows (correlation {CorrelationId}).",
            "notes.notes",
            query.RequestedByUserId,
            query.TenantId,
            outcome,
            rows,
            query.CorrelationId
        );
}
