using BuildingBlocks.Messaging.CustomerIntegrationEvents;

namespace TaxVision.Postmaster.Application.Abstractions;

/// <summary>
/// D-82 (PB-07): quita de los envíos de la oficina lo que identifica al cliente borrado. Postmaster no guarda el
/// cliente: busca por los correos que manda Customer.
/// </summary>
public interface IPostmasterCustomerErasure
{
    string Service { get; }

    /// <param name="ownEmails">Correos que solo usaba el cliente: se quitan dirección, nombre y asunto.</param>
    /// <param name="sharedEmails">Correos que usa también otro cliente vivo: solo se quitan dirección y nombre.</param>
    Task<CustomerErasureOutcome> EraseAsync(
        Guid tenantId,
        IReadOnlyCollection<string> ownEmails,
        IReadOnlyCollection<string> sharedEmails,
        CancellationToken ct
    );
}
