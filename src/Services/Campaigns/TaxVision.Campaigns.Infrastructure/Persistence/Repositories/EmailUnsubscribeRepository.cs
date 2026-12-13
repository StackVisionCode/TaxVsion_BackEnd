using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain;
using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class EmailUnsubscribeRepository(CampaignsDbContext db) : IEmailUnsubscribeRepository
{
    // El endpoint público no tiene oficina: el token (aleatorio y único) es la única llave. Se busca por su hash.
    public Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct)
    {
        var hash = EmailUnsubscribe.HashToken(token);
        return db
            .EmailUnsubscribes.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Tokens.Any(t => t.TokenHash == hash), ct);
    }

    public async Task<IReadOnlyList<EmailUnsubscribe>> ListByEmailsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emails,
        CancellationToken ct
    )
    {
        var normalized = emails
            .Select(EmailAddress.Normalize)
            .Where(e => e is not null)
            .Select(e => e!)
            .Distinct()
            .ToArray();
        if (normalized.Length == 0)
            return [];
        return await db
            .EmailUnsubscribes.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && normalized.Contains(u.Email))
            .ToListAsync(ct);
    }

    public async Task AddAsync(EmailUnsubscribe row, CancellationToken ct) =>
        await db.EmailUnsubscribes.AddAsync(row, ct);
}
