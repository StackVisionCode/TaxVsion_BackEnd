using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Domain.Rates;

namespace TaxVision.Sms.Infrastructure.Persistence.Repositories;

public sealed class SmsRateRepository(SmsDbContext db) : ISmsRateRepository
{
    public async Task<IReadOnlyList<SmsRate>> ListAsync(CancellationToken ct) =>
        await db.SmsRates.OrderBy(r => r.DestinationPrefix).ToListAsync(ct);

    public async Task AddAsync(SmsRate rate, CancellationToken ct) => await db.SmsRates.AddAsync(rate, ct);

    public void Remove(SmsRate rate) => db.SmsRates.Remove(rate);
}
