using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;

namespace TaxVision.Notification.Infrastructure.Persistence.Repositories;

public sealed class PlatformEmailAccountRepository(NotificationDbContext db) : IPlatformEmailAccountRepository
{
    public async Task<IReadOnlyList<PlatformEmailAccount>> ListAsync(CancellationToken ct) =>
        await db.PlatformEmailAccounts.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);

    public Task<PlatformEmailAccount?> GetAsync(string code, CancellationToken ct) =>
        db.PlatformEmailAccounts.FirstOrDefaultAsync(x => x.Code == code, ct);

    public async Task AddAsync(PlatformEmailAccount account, CancellationToken ct) =>
        await db.PlatformEmailAccounts.AddAsync(account, ct);
}
