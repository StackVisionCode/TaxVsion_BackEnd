using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence;

/// <summary>IA-08: un modelo con cifrado y otro sin él; el convertidor guarda el protector.</summary>
internal sealed class FinancialInsightsModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is FinancialInsightsDbContext financial
            ? (context.GetType(), financial.ModelProtector, designTime)
            : (context.GetType(), designTime);
}
