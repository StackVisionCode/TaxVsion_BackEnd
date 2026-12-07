using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Infrastructure.Persistence.Repositories;

public sealed class SmsProviderAccountRepository(SmsDbContext db) : ISmsProviderAccountRepository
{
    public async Task<IReadOnlyList<SmsProviderAccount>> ListAsync(CancellationToken ct) =>
        await db.SmsProviderAccounts.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);

    public Task<SmsProviderAccount?> GetAsync(string code, CancellationToken ct) =>
        db.SmsProviderAccounts.FirstOrDefaultAsync(x => x.Code == code, ct);

    public async Task AddAsync(SmsProviderAccount account, CancellationToken ct) =>
        await db.SmsProviderAccounts.AddAsync(account, ct);

    public Task<SmsRoutingPolicy?> GetRoutingAsync(CancellationToken ct) =>
        db.SmsRoutingPolicies.FirstOrDefaultAsync(ct);

    public async Task AddRoutingAsync(SmsRoutingPolicy policy, CancellationToken ct) =>
        await db.SmsRoutingPolicies.AddAsync(policy, ct);
}
