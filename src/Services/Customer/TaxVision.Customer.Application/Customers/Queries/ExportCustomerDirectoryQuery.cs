using System.Globalization;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.FiscalProfiles;

namespace TaxVision.Customer.Application.Customers.Queries;

/// <summary>CSV del directorio de la oficina del token (DV2-23b). Solo TenantAdmin; el tenant nunca viene de parámetros.</summary>
public sealed record ExportCustomerDirectoryQuery(
    Guid TenantId,
    Guid RequestedByUserId,
    CustomerStatusFilter Status,
    string? IpAddress,
    string? UserAgent,
    string CorrelationId
);

public sealed record CustomerDirectoryExport(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    string FileName
);

public static class CustomerDirectoryExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The directory has more than 100,000 clients. Filter by status and export again."
    );
}

public static class ExportCustomerDirectoryHandler
{
    public const int MaxRows = 100_000;
    public const int PageSize = 1_000;

    private const string UnknownStaff = "Unknown user";

    public static readonly IReadOnlyList<string> Headers =
    [
        "Name",
        "Type",
        "Status",
        "Email",
        "Phone",
        "Created (UTC)",
        "Assigned staff",
        "Tax ID",
    ];

    public static async Task<Result<CustomerDirectoryExport>> Handle(
        ExportCustomerDirectoryQuery query,
        ICustomerDirectoryExportReader reader,
        IStaffNameDirectory staff,
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(query.TenantId, query.Status, ct);
        if (total > MaxRows)
        {
            await RecordAsync(query, audit, unitOfWork, "denied.too_large", total, ct);
            return Result.Failure<CustomerDirectoryExport>(CustomerDirectoryExportErrors.TooLarge);
        }

        var names = await staff.GetNamesAsync(query.TenantId, ct);
        var rows = new List<IReadOnlyList<string?>>(total);
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(query.TenantId, query.Status, pageIndex, PageSize, ct);
            rows.AddRange(
                page.Select(row =>
                    ToCells(row, names, MaskTaxIdentifier(row.FiscalSubjectKind, row.TaxIdentifierLast4))
                )
            );
            // Si crece entre el conteo y la lectura, el tope se respeta igual.
            if (rows.Count > MaxRows)
            {
                await RecordAsync(query, audit, unitOfWork, "denied.too_large", rows.Count, ct);
                return Result.Failure<CustomerDirectoryExport>(CustomerDirectoryExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        await RecordAsync(query, audit, unitOfWork, "granted", rows.Count, ct);
        return Result.Success(
            new CustomerDirectoryExport(Headers, rows, $"customer-directory-{DateTime.UtcNow:yyyyMMdd}.csv")
        );
    }

    internal static IReadOnlyList<string?> ToCells(
        CustomerDirectoryExportRow row,
        IReadOnlyDictionary<Guid, string> names,
        string taxIdentifier
    ) =>
        [
            SafeText(row.DisplayName),
            row.Kind.ToString(),
            row.Status.ToString(),
            SafeText(row.PrimaryEmail),
            SafeText(PhoneForDisplay(row.PrimaryPhone)),
            row.CreatedAtUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SafeText(
                string.Join(
                    "; ",
                    row.AssigneeUserIds.Select(id => names.GetValueOrDefault(id, UnknownStaff))
                        .Order(StringComparer.OrdinalIgnoreCase)
                )
            ),
            taxIdentifier,
        ];

    /// <summary>Solo los últimos 4: «•••-••-1234» (SSN/ITIN) o «••-•••1234» (EIN). Nada si no son 4 dígitos.</summary>
    public static string MaskTaxIdentifier(FiscalSubjectKind? kind, string? last4)
    {
        if (last4 is not { Length: 4 } || !last4.All(char.IsAsciiDigit))
            return string.Empty;
        return kind == FiscalSubjectKind.Business ? $"••-•••{last4}" : $"•••-••-{last4}";
    }

    // E.164 en grupos legibles: «(555) 123-4567» para +1; si no, bloques de 4 tras el código.
    internal static string? PhoneForDisplay(string? e164)
    {
        if (string.IsNullOrEmpty(e164) || e164[0] != '+' || !e164[1..].All(char.IsAsciiDigit))
            return e164;
        var digits = e164[1..];
        if (digits.Length == 11 && digits[0] == '1')
            return $"({digits[1..4]}) {digits[4..7]}-{digits[7..]}";
        var groups = Enumerable
            .Range(0, (digits.Length + 3) / 4)
            .Select(i => digits.Substring(Math.Max(0, digits.Length - (i + 1) * 4), Math.Min(4, digits.Length - i * 4)))
            .Reverse();
        return "+" + string.Join(' ', groups);
    }

    // Texto libre que empieza como fórmula se neutraliza para que una hoja de cálculo no lo ejecute.
    internal static string? SafeText(string? value) =>
        value is { Length: > 0 } && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    private static async Task RecordAsync(
        ExportCustomerDirectoryQuery query,
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        string outcome,
        int rows,
        CancellationToken ct
    )
    {
        var log = CustomerAuditLog.Create(
            query.TenantId,
            Guid.Empty,
            query.RequestedByUserId,
            CustomerAuditAction.DirectoryExported,
            outcome,
            query.IpAddress,
            query.UserAgent,
            query.CorrelationId,
            $"{{\"rows\":{rows},\"status\":\"{query.Status}\"}}",
            DateTime.UtcNow
        );
        await audit.AddAsync(log, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
