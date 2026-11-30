using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Infrastructure.Persistence.Repositories;

public sealed class SignatureQuotaPolicyRepository(SignatureDbContext db) : ISignatureQuotaPolicyRepository
{
    public Task<SignatureQuotaPolicy?> GetAsync(CancellationToken ct) =>
        db.SignatureQuotaPolicies.FirstOrDefaultAsync(p => p.Id == SignatureQuotaPolicy.GlobalId, ct);

    public async Task<SignatureQuotaMode?> GetModeAsync(CancellationToken ct) =>
        await db
            .SignatureQuotaPolicies.AsNoTracking()
            .Where(p => p.Id == SignatureQuotaPolicy.GlobalId)
            .Select(p => (SignatureQuotaMode?)p.Mode)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<SignatureQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db.SignatureQuotaPolicyChanges.AsNoTracking().OrderByDescending(c => c.AtUtc).Take(take).ToListAsync(ct);

    public async Task AddAsync(SignatureQuotaPolicy policy, CancellationToken ct) =>
        await db.SignatureQuotaPolicies.AddAsync(policy, ct);
}
