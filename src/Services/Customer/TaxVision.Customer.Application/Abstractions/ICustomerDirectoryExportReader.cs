using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.FiscalProfiles;

namespace TaxVision.Customer.Application.Abstractions;

/// <summary>Fila del CSV del directorio. Del identificador fiscal solo viajan el tipo y los últimos 4.</summary>
public sealed record CustomerDirectoryExportRow(
    string DisplayName,
    CustomerKind Kind,
    CustomerStatus Status,
    string? PrimaryEmail,
    string? PrimaryPhone,
    DateTime CreatedAtUtc,
    FiscalSubjectKind? FiscalSubjectKind,
    string? TaxIdentifierLast4,
    IReadOnlyList<Guid> AssigneeUserIds,
    Guid CustomerId = default
);

/// <summary>Lee el directorio de una oficina por páginas, sin cargarlo entero (DV2-23b).</summary>
public interface ICustomerDirectoryExportReader
{
    Task<int> CountAsync(Guid tenantId, CustomerStatusFilter status, CancellationToken ct);

    /// <summary>Página <paramref name="pageIndex"/> (desde 0), ordenada por nombre e id.</summary>
    Task<IReadOnlyList<CustomerDirectoryExportRow>> ReadPageAsync(
        Guid tenantId,
        CustomerStatusFilter status,
        int pageIndex,
        int size,
        CancellationToken ct
    );
}

/// <summary>Nombres visibles del staff de la oficina del actor. Vacío si no se pueden leer.</summary>
public interface IStaffNameDirectory
{
    Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(Guid tenantId, CancellationToken ct);
}
