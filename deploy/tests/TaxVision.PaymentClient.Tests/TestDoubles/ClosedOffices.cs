using TaxVision.PaymentClient.Application.Abstractions;

namespace TaxVision.PaymentClient.Tests.TestDoubles;

/// <summary>Ninguna oficina puede cobrar (suspendida, cerrada o sin plan).</summary>
internal sealed class ClosedOffices : IOfficePaymentAvailability
{
    public Task<bool> AcceptsPaymentsAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(false);
}
