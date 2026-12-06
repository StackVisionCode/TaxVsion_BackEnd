using TaxVision.PaymentClient.Application.Abstractions;

namespace TaxVision.PaymentClient.Tests.TestDoubles;

/// <summary>Toda oficina puede cobrar: para las pruebas que no tratan del estado de la oficina.</summary>
internal sealed class OpenOffices : IOfficePaymentAvailability
{
    public Task<bool> AcceptsPaymentsAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(true);
}
