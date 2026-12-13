using System.Security.Cryptography;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers.Commands.RevealTaxIdentifier;
using TaxVision.Customer.Application.Customers.Queries;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Domain.Relations;

namespace TaxVision.Customer.Application.Customers.Exports;

/// <summary>
/// CP-08 (D-45): el directorio con el identificador fiscal completo. Solo el TenantAdmin recién reautenticado (lo exige
/// la API); la oficina sale del token.
/// </summary>
public sealed record ExportFullTaxIdsCommand(
    Guid TenantId,
    Guid RequestedByUserId,
    string? IpAddress,
    string? UserAgent,
    string CorrelationId
);

/// <summary>Enlace relativo al Gateway y contraseña del ZIP; la contraseña no se guarda en ningún lado.</summary>
public sealed record FullTaxIdExportResponse(
    string Url,
    string Password,
    DateTime ExpiresAtUtc,
    string FileName,
    int Rows
);

public static class ExportFullTaxIdsHandler
{
    private const string Unreadable = "Unavailable";

    // El cónyuge o dependiente va justo debajo de su cliente; las dos columnas quedan vacías en el cliente.
    private static readonly IReadOnlyList<string> Headers =
    [
        .. ExportCustomerDirectoryHandler.Headers,
        "Relationship",
        "Related client",
    ];

    public static async Task<Result<FullTaxIdExportResponse>> Handle(
        ExportFullTaxIdsCommand command,
        ICustomerDirectoryExportReader reader,
        ITaxIdentifierCipherReader ciphers,
        ISensitiveDataProtector protector,
        IStaffNameDirectory staff,
        IProtectedCsvArchive archive,
        IFullTaxIdExportStore store,
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(command.TenantId, CustomerStatusFilter.All, ct);
        if (total > ExportCustomerDirectoryHandler.MaxRows)
        {
            await RecordAsync(command, audit, unitOfWork, "denied.too_large", total, ct);
            return Result.Failure<FullTaxIdExportResponse>(CustomerDirectoryExportErrors.TooLarge);
        }

        var names = await staff.GetNamesAsync(command.TenantId, ct);
        var rows = new List<IReadOnlyList<string?>>(total);
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(
                command.TenantId,
                CustomerStatusFilter.All,
                pageIndex,
                ExportCustomerDirectoryHandler.PageSize,
                ct
            );
            Guid[] customerIds = [.. page.Select(row => row.CustomerId)];
            var taxIds = await ciphers.ReadAsync(command.TenantId, customerIds, ct);
            var related = await ciphers.ReadRelatedAsync(command.TenantId, customerIds, ct);
            foreach (var row in page)
            {
                rows.Add([
                    .. ExportCustomerDirectoryHandler.ToCells(row, names, FullTaxIdentifier(row, taxIds, protector)),
                    null,
                    null,
                ]);
                rows.AddRange(related[row.CustomerId].Select(relation => ToCells(relation, row, protector)));
            }
            if (rows.Count > ExportCustomerDirectoryHandler.MaxRows)
            {
                await RecordAsync(command, audit, unitOfWork, "denied.too_large", rows.Count, ct);
                return Result.Failure<FullTaxIdExportResponse>(CustomerDirectoryExportErrors.TooLarge);
            }
            if (page.Count < ExportCustomerDirectoryHandler.PageSize)
                break;
        }

        var token = FullTaxIdExportLinks.NewToken();
        var password = FullTaxIdExportLinks.NewPassword();
        var content = archive.Write("client-directory-full.csv", Headers, rows, password);
        var expiresAtUtc = DateTime.UtcNow.Add(FullTaxIdExportLinks.Lifetime);
        // Antes de auditar: si la auditoría falla, el enlace nunca sale y vence solo.
        await store.SaveAsync(
            FullTaxIdExportLinks.Hash(token),
            new FullTaxIdExportFile(
                command.TenantId,
                command.RequestedByUserId,
                FullTaxIdExportLinks.ArchiveName,
                content
            ),
            FullTaxIdExportLinks.Lifetime,
            ct
        );
        await RecordAsync(command, audit, unitOfWork, "granted", rows.Count, ct);

        return Result.Success(
            new FullTaxIdExportResponse(
                FullTaxIdExportLinks.DownloadPathPrefix + token,
                password,
                expiresAtUtc,
                FullTaxIdExportLinks.ArchiveName,
                rows.Count
            )
        );
    }

    private static IReadOnlyList<string?> ToCells(
        RelatedTaxIdentifier relation,
        CustomerDirectoryExportRow client,
        ISensitiveDataProtector protector
    ) =>
        [
            ExportCustomerDirectoryHandler.SafeText(relation.Name),
            nameof(CustomerKind.Individual),
            relation.IsActive ? "Active" : "Inactive",
            ExportCustomerDirectoryHandler.SafeText(relation.Email),
            ExportCustomerDirectoryHandler.SafeText(ExportCustomerDirectoryHandler.PhoneForDisplay(relation.Phone)),
            null,
            null,
            FullTaxIdentifier(relation.Cipher, FiscalSubjectKind.Individual, protector),
            relation.Purposes.HasFlag(RelationPurpose.Dependent) && relation.Relationship != RelationshipKind.Spouse
                ? $"{relation.Relationship} (dependent)"
                : relation.Relationship.ToString(),
            ExportCustomerDirectoryHandler.SafeText(client.DisplayName),
        ];

    // Un cifrado que no abre no tumba la exportación de los demás.
    private static string FullTaxIdentifier(
        CustomerDirectoryExportRow row,
        IReadOnlyDictionary<Guid, byte[]> ciphers,
        ISensitiveDataProtector protector
    )
    {
        if (row.FiscalSubjectKind is not { } kind || !ciphers.TryGetValue(row.CustomerId, out var cipher))
            return string.Empty;
        return FullTaxIdentifier(cipher, kind, protector);
    }

    private static string FullTaxIdentifier(byte[] cipher, FiscalSubjectKind kind, ISensitiveDataProtector protector)
    {
        try
        {
            return RevealTaxIdentifierHandler.FormatForDisplay(protector.Unprotect(cipher), kind);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return Unreadable;
        }
    }

    private static async Task RecordAsync(
        ExportFullTaxIdsCommand command,
        ICustomerAuditWriter audit,
        IUnitOfWork unitOfWork,
        string outcome,
        int rows,
        CancellationToken ct
    )
    {
        var log = CustomerAuditLog.Create(
            command.TenantId,
            Guid.Empty,
            command.RequestedByUserId,
            CustomerAuditAction.FullTaxIdsExported,
            outcome,
            command.IpAddress,
            command.UserAgent,
            command.CorrelationId,
            $"{{\"rows\":{rows}}}",
            DateTime.UtcNow
        );
        await audit.AddAsync(log, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
