using BuildingBlocks.Messaging.CustomerIntegrationEvents;

namespace TaxVision.Signature.Application.Purge;

/// <summary>
/// PB-07: lo que impide borrar un cliente en Firmas: solicitudes en legal hold y la última declaración firmada
/// (plazo de §6107, que calcula Customer).
/// </summary>
public interface ICustomerErasureHoldsReader
{
    Task<CustomerErasureHoldsResponse> ReadAsync(Guid tenantId, Guid customerId, CancellationToken ct);
}
