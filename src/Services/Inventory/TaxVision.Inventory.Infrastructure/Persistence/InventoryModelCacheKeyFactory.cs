using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TaxVision.Inventory.Infrastructure.Persistence;

// El modelo con cifrado y el modelo sin cifrado (diseño, pruebas viejas) no comparten caché.
internal sealed class InventoryModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is InventoryDbContext inventory
            ? (context.GetType(), inventory.ModelProtector, designTime)
            : (context.GetType(), designTime);
}
