using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Repositories;

public sealed class PlatformPaymentProviderRepository(PaymentAppDbContext db) : IPlatformPaymentProviderRepository
{
    public async Task<IReadOnlyList<PlatformPaymentProvider>> ListAsync(CancellationToken ct = default) =>
        await db.PlatformPaymentProviders.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);

    public Task<PlatformPaymentProvider?> GetAsync(PaymentProviderCode code, CancellationToken ct = default) =>
        db.PlatformPaymentProviders.FirstOrDefaultAsync(x => x.Code == code, ct);

    public async Task AddAsync(PlatformPaymentProvider provider, CancellationToken ct = default) =>
        await db.PlatformPaymentProviders.AddAsync(provider, ct);
}
