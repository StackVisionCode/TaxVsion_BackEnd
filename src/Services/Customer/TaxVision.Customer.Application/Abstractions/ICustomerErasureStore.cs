using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Application.Abstractions;

/// <summary>PB-07: consulta a CloudStorage y a Firmas los legal holds y la última declaración firmada.</summary>
public interface ICustomerErasureHoldsClient
{
    Task<Result<CustomerErasureHoldsResponse>> GetFileHoldsAsync(Guid tenantId, Guid customerId, CancellationToken ct);

    Task<Result<CustomerErasureHoldsResponse>> GetSignatureHoldsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    );
}

/// <summary>PB-07: corridas de "Delete client" y el borrado de lo que Customer guarda del cliente.</summary>
public interface ICustomerErasureStore
{
    Task AddAsync(CustomerErasure erasure, CancellationToken ct);

    /// <summary>La última corrida del cliente, con sus pasos y con seguimiento.</summary>
    Task<CustomerErasure?> GetLatestAsync(Guid tenantId, Guid customerId, CancellationToken ct);

    /// <summary>La corrida con sus pasos, reservada hasta el commit: los servicios contestan casi a la vez.</summary>
    Task<CustomerErasure?> GetForAcknowledgementAsync(Guid tenantId, Guid erasureId, CancellationToken ct);

    /// <summary>
    /// Borra direcciones, contactos, relaciones con su perfil fiscal, el perfil fiscal (SSN/ITIN) y los datos del
    /// cliente en las filas de importación. Idempotente; devuelve las filas tocadas.
    /// </summary>
    Task<long> EraseOwnedDataAsync(Guid tenantId, Guid customerId, CancellationToken ct);

    /// <summary>
    /// D-82: correos del cliente (principal y de contacto) en minúsculas, separados en los que solo usa él y los que
    /// también usa otro cliente vivo de la oficina. Leer antes de anonimizar.
    /// </summary>
    Task<CustomerErasureEmails> GetEmailsAsync(Guid tenantId, Guid customerId, CancellationToken ct);
}

/// <summary>D-82: correos que viajan a Postmaster con el borrado.</summary>
public sealed record CustomerErasureEmails(IReadOnlyList<string> Own, IReadOnlyList<string> Shared);

/// <summary>PB-07: bandeja de solicitudes de privacidad y sus reglas en la base.</summary>
public interface IPrivacyRequestRepository
{
    Task AddAsync(PrivacyRequest request, CancellationToken ct);

    Task<PrivacyRequest?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct);

    /// <summary>Solicitudes de la oficina con el nombre visible del cliente, las abiertas primero.</summary>
    Task<IReadOnlyList<PrivacyRequestRow>> ListAsync(Guid tenantId, bool includeClosed, CancellationToken ct);

    /// <summary>La fila de reglas con seguimiento, o los valores por defecto si no existe.</summary>
    Task<PrivacySettings> GetSettingsAsync(CancellationToken ct);

    /// <summary>PB-08: el miembro del equipo ya tiene un pedido de borrado abierto.</summary>
    Task<bool> HasOpenStaffRequestAsync(Guid tenantId, Guid staffUserId, CancellationToken ct);
}

public sealed record PrivacyRequestRow(PrivacyRequest Request, string CustomerDisplayName);
