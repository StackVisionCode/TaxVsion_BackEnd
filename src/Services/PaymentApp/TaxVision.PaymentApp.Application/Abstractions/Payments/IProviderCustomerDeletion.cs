using BuildingBlocks.Results;

namespace TaxVision.PaymentApp.Application.Abstractions.Payments;

/// <summary>
/// CP-06: capacidad opcional de un provider: borrar el customer de la oficina (y con él sus métodos guardados) al purgarla.
/// Aparte de <see cref="IPaymentProvider"/> porque no todos guardan customers. Borrar uno que ya no existe es éxito.
/// </summary>
public interface IProviderCustomerDeletion
{
    Task<Result> DeleteCustomerAsync(string customerReference, CancellationToken ct);
}
