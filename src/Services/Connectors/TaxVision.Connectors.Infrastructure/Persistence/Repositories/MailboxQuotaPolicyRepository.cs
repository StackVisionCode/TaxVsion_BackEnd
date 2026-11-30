using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Accounts.QuotaPolicy;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Infrastructure.Persistence.Repositories;

public sealed class MailboxQuotaPolicyRepository(ConnectorsDbContext db) : IMailboxQuotaPolicyRepository
{
    public Task<MailboxQuotaPolicy?> GetAsync(CancellationToken ct) =>
        db.MailboxQuotaPolicies.FirstOrDefaultAsync(p => p.Id == MailboxQuotaPolicy.GlobalId, ct);

    public async Task<MailboxCapacityMode?> GetModeAsync(CancellationToken ct) =>
        await db
            .MailboxQuotaPolicies.AsNoTracking()
            .Where(p => p.Id == MailboxQuotaPolicy.GlobalId)
            .Select(p => (MailboxCapacityMode?)p.Mode)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<MailboxQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db.MailboxQuotaPolicyChanges.AsNoTracking().OrderByDescending(c => c.AtUtc).Take(take).ToListAsync(ct);

    public async Task AddAsync(MailboxQuotaPolicy policy, CancellationToken ct) =>
        await db.MailboxQuotaPolicies.AddAsync(policy, ct);
}
