using Microsoft.EntityFrameworkCore;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Wallet;

namespace TaxVision.Wallet.Infrastructure.Persistence.Repositories;

/// <summary>Gasto global agregado en SQL: cruza todas las oficinas, sin traer el ledger a memoria.</summary>
public sealed class PlatformWalletReader(WalletDbContext db) : IPlatformWalletReader
{
    public async Task<PlatformWalletSpendView> GetSpendAsync(
        DateTime fromUtc,
        DateTime toUtcExclusive,
        int top,
        CancellationToken ct = default
    )
    {
        var entries = db
            .LedgerEntries.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.CreatedAtUtc >= fromUtc && e.CreatedAtUtc < toUtcExclusive);

        var byMovement = await entries
            .GroupBy(e => new { e.Movement, Credit = e.DeltaPostedMicros > 0 })
            .Select(g => new
            {
                g.Key.Movement,
                g.Key.Credit,
                Posted = g.Sum(e => e.DeltaPostedMicros),
            })
            .ToListAsync(ct);

        long Sum(Func<MovementType, bool> movement, bool? credit = null) =>
            byMovement.Where(m => movement(m.Movement) && (credit is null || m.Credit == credit)).Sum(m => m.Posted);

        // Gastado = Consume − UsageRefund (los deltas de Consume son negativos).
        var spent = -Sum(m => m is MovementType.Consume or MovementType.UsageRefund);

        var topTenants = await entries
            .Where(e => e.Movement == MovementType.Consume || e.Movement == MovementType.UsageRefund)
            .GroupBy(e => e.TenantId)
            .Select(g => new { TenantId = g.Key, Spent = -g.Sum(e => e.DeltaPostedMicros) })
            .Where(t => t.Spent > 0)
            .OrderByDescending(t => t.Spent)
            .Take(top)
            .ToListAsync(ct);

        var wallets = db
            .Wallets.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(w => w.Currency == Domain.Wallet.Wallet.DefaultCurrency);
        var balances = await wallets
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                Frozen = g.Count(w => w.Status == WalletStatus.Frozen),
                Posted = g.Sum(w => w.PostedMicros),
                Held = g.Sum(w => w.HeldMicros),
            })
            .SingleOrDefaultAsync(ct);

        return new PlatformWalletSpendView(
            fromUtc,
            toUtcExclusive,
            Domain.Wallet.Wallet.DefaultCurrency,
            spent,
            // Recargado neto: menos lo reembolsado o disputado.
            Sum(m => m is MovementType.TopUp or MovementType.FundingReversal),
            Sum(m => m is MovementType.Reward or MovementType.RewardReversal),
            Sum(m => m is MovementType.Adjustment, credit: true),
            -Sum(m => m is MovementType.Adjustment, credit: false),
            balances?.Count ?? 0,
            balances?.Frozen ?? 0,
            balances?.Posted ?? 0,
            balances?.Held ?? 0,
            topTenants.Select(t => new PlatformTenantSpendView(t.TenantId, t.Spent)).ToList()
        );
    }
}
