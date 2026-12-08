using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Application.Push.Apple;
using TaxVision.Notification.Domain.Pushing;

namespace TaxVision.Notification.Infrastructure.Persistence.Repositories;

public sealed class AppleCallPushAccountRepository(NotificationDbContext db) : IAppleCallPushAccountRepository
{
    public Task<AppleCallPushAccount?> GetAsync(CancellationToken ct) =>
        db.AppleCallPushAccounts.FirstOrDefaultAsync(x => x.Id == AppleCallPushAccount.SingletonId, ct);

    public async Task AddAsync(AppleCallPushAccount account, CancellationToken ct) =>
        await db.AppleCallPushAccounts.AddAsync(account, ct);
}
