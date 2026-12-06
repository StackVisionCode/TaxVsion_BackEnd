using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Infrastructure.Persistence;

namespace TaxVision.FinancialInsights.Infrastructure.Platform;

public sealed class AiModelPriceRepository(FinancialInsightsDbContext db) : IAiModelPriceRepository
{
    public async Task<IReadOnlyList<AiModelPrice>> ListAsync(CancellationToken ct) =>
        await db.AiModelPrices.ToListAsync(ct);

    public async Task<IReadOnlyList<AiModelPrice>> ListForModelAsync(string model, CancellationToken ct) =>
        await db.AiModelPrices.Where(p => p.Model == model).ToListAsync(ct);

    public async Task AddAsync(AiModelPrice price, CancellationToken ct) => await db.AiModelPrices.AddAsync(price, ct);
}
