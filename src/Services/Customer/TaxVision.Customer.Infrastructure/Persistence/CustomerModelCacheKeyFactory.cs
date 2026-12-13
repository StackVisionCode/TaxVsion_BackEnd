using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TaxVision.Customer.Infrastructure.Persistence;

// El modelo con cifrado y el modelo sin cifrado (diseño, pruebas viejas) no comparten caché.
internal sealed class CustomerModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is CustomerDbContext customer
            ? (context.GetType(), customer.ModelProtector, designTime)
            : (context.GetType(), designTime);
}
