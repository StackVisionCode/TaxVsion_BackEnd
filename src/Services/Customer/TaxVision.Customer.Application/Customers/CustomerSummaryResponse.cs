using TaxVision.Customer.Domain.Customers;

namespace TaxVision.Customer.Application.Customers;

public sealed record CustomerSummaryResponse(
    Guid Id,
    CustomerKind Kind,
    CustomerStatus Status,
    string DisplayName,
    string? PrimaryEmail,
    string? PrimaryPhone,
    DateTime CreatedAtUtc,
    // Staff asignado (M:N) — para pintar los avatares de asignados en el directorio. El nombre lo resuelve el front.
    IReadOnlyList<Guid> AssigneeUserIds,
    // Foto vigente del cliente (null = iniciales). URL: /storage/avatars/{AvatarFileId}.
    Guid? AvatarFileId = null,
    // Estado de la dirección principal en EE. UU.: Campaigns mide la franja TCPA en la zona del cliente (CA-03).
    string? PrimaryRegion = null,
    // PB-07: el cliente se borró con "Delete client".
    DateTime? AnonymizedAtUtc = null
);
