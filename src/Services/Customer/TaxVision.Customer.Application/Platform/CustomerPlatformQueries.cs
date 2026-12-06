using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Customer.Application.Platform;

/// <summary>Conteos de clientes de una oficina para la consola. Solo números: nunca nombres, contactos ni ids.</summary>
public sealed record CustomerTenantSummaryResponse(
    int Total,
    int Active,
    int Inactive,
    int Archived,
    int Individuals,
    int Businesses
);

/// <summary>
/// Un revelado del identificador fiscal o una exportación del directorio, como metadato: quién, cuándo, resultado y
/// sobre qué cliente (null en la exportación). Nunca el valor, la IP ni el navegador.
/// </summary>
public sealed record CustomerRevealAuditEntryResponse(
    Guid? CustomerId,
    Guid ActorUserId,
    string Action,
    string Outcome,
    DateTime OccurredAtUtc
);

/// <summary>Lectura de plataforma (CQRS): la oficina sale de la ruta, nunca del token del operador.</summary>
public interface ICustomerPlatformReadService
{
    Task<CustomerTenantSummaryResponse> GetTenantSummaryAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Revelados y exportaciones de la oficina, del más reciente al más viejo.</summary>
    Task<PagedResult<CustomerRevealAuditEntryResponse>> ListRevealAuditAsync(
        Guid tenantId,
        int page,
        int size,
        CancellationToken ct
    );
}

public sealed record GetCustomerTenantSummaryQuery(Guid TenantId);

public sealed record ListCustomerRevealAuditQuery(
    Guid TenantId,
    int Page,
    int Size,
    PlatformOperatorStamp? Operator = null
);
