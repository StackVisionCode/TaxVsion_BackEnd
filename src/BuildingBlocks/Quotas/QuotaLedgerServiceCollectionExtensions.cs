using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingBlocks.Quotas;

public static class QuotaLedgerServiceCollectionExtensions
{
    /// <summary>Registra el libro sobre el DbContext del servicio (scoped, misma unidad de trabajo que el handler).</summary>
    public static IServiceCollection AddQuotaLedger<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IQuotaLedger>(sp => new QuotaLedger(
            sp.GetRequiredService<TContext>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        return services;
    }
}
