using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using static BuildingBlocks.Common.OfficeExportCells;

namespace TaxVision.Sms.Application.Messages.Exports;

/// <summary>
/// CP-08 (D-45): todos los SMS de la oficina del token y su lista de bajas, para el TenantAdmin (también con la
/// oficina cerrada o bloqueada). Sin costos del proveedor ni identificadores internos del envío.
/// </summary>
public sealed record ExportOfficeSmsQuery(Guid TenantId, Guid RequestedByUserId, string CorrelationId);

public sealed record SmsExportMessageRow(
    Guid Id,
    DateTime CreatedAtUtc,
    Guid CustomerId,
    string? RecipientName,
    string To,
    string Body,
    string Status,
    int? Segments,
    string? SourceContext,
    Guid? SentByUserId,
    DateTime? DeliveredAtUtc,
    DateTime? FailedAtUtc,
    string? FailureReason,
    IReadOnlyList<string> MediaNames
);

public sealed record SmsExportOptOutRow(
    Guid CustomerId,
    string PhoneE164,
    string Status,
    string? LastKeyword,
    DateTime? OptedOutAtUtc,
    DateTime? OptedInAtUtc
);

/// <summary>Lectura de los SMS de una oficina, sin filtro de asignación.</summary>
public interface ISmsOfficeExportReader
{
    Task<int> CountMessagesAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Página de SMS en orden de creación.</summary>
    Task<IReadOnlyList<SmsExportMessageRow>> ReadMessagesAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<SmsExportOptOutRow>> ReadOptOutsAsync(Guid tenantId, CancellationToken ct = default);
}

public static class OfficeSmsExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The office has more text messages than one export can hold. Contact support to get the full export."
    );
}

public static class ExportOfficeSmsHandler
{
    public const int MaxMessages = 500_000;
    public const int PageSize = 2_000;

    public static readonly IReadOnlyList<string> MessageHeaders =
    [
        "Message ID",
        "Created at (UTC)",
        "Customer ID",
        "Recipient",
        "To",
        "Text",
        "Status",
        "Segments",
        "Source",
        "Sent by user ID",
        "Delivered at (UTC)",
        "Failed at (UTC)",
        "Failure reason",
        "Media",
    ];

    public static readonly IReadOnlyList<string> OptOutHeaders =
    [
        "Customer ID",
        "Phone",
        "Status",
        "Last keyword",
        "Opted out at (UTC)",
        "Opted in at (UTC)",
    ];

    public static async Task<Result<OfficeDataExport>> Handle(
        ExportOfficeSmsQuery query,
        ISmsOfficeExportReader reader,
        ILogger<ExportOfficeSmsQuery> logger,
        CancellationToken ct
    )
    {
        var total = await reader.CountMessagesAsync(query.TenantId, ct);
        if (total > MaxMessages)
        {
            Audit(logger, query, "denied.too_large", total);
            return Result.Failure<OfficeDataExport>(OfficeSmsExportErrors.TooLarge);
        }

        var messages = new List<IReadOnlyList<string?>>(total);
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadMessagesAsync(query.TenantId, pageIndex, PageSize, ct);
            messages.AddRange(page.Select(MessageRow));
            if (messages.Count > MaxMessages)
            {
                Audit(logger, query, "denied.too_large", messages.Count);
                return Result.Failure<OfficeDataExport>(OfficeSmsExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        var optOuts = (await reader.ReadOptOutsAsync(query.TenantId, ct)).Select(OptOutRow).ToList();

        Audit(logger, query, "granted", messages.Count);
        return Result.Success(
            new OfficeDataExport(
                "text-messages",
                [
                    new OfficeExportTable("text-messages.csv", MessageHeaders, messages),
                    new OfficeExportTable("text-message-opt-outs.csv", OptOutHeaders, optOuts),
                ]
            )
        );
    }

    private static IReadOnlyList<string?> MessageRow(SmsExportMessageRow row) =>
        [
            row.Id.ToString(),
            Utc(row.CreatedAtUtc),
            Id(row.CustomerId),
            Text(row.RecipientName),
            row.To,
            Text(row.Body),
            row.Status,
            row.Segments is { } segments ? Number(segments) : null,
            Text(row.SourceContext),
            Id(row.SentByUserId),
            Utc(row.DeliveredAtUtc),
            Utc(row.FailedAtUtc),
            Text(row.FailureReason),
            Text(string.Join("; ", row.MediaNames)),
        ];

    private static IReadOnlyList<string?> OptOutRow(SmsExportOptOutRow row) =>
        [
            Id(row.CustomerId),
            row.PhoneE164,
            row.Status,
            Text(row.LastKeyword),
            Utc(row.OptedOutAtUtc),
            Utc(row.OptedInAtUtc),
        ];

    // Auditoría de la descarga: quién, de qué oficina, resultado y cuántos SMS; nunca el contenido.
    private static void Audit(ILogger logger, ExportOfficeSmsQuery query, string outcome, int rows) =>
        logger.LogInformation(
            "Office export {Export} by user {UserId} of tenant {TenantId}: {Outcome}, {Rows} rows (correlation {CorrelationId}).",
            "sms.messages",
            query.RequestedByUserId,
            query.TenantId,
            outcome,
            rows,
            query.CorrelationId
        );
}
