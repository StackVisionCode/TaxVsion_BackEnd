using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.Abstractions;

public interface IPlatformPaymentProviderRepository
{
    Task<IReadOnlyList<PlatformPaymentProvider>> ListAsync(CancellationToken ct = default);

    Task<PlatformPaymentProvider?> GetAsync(PaymentProviderCode code, CancellationToken ct = default);

    Task AddAsync(PlatformPaymentProvider provider, CancellationToken ct = default);
}
