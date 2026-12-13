using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TaxVision.Notification.Infrastructure.Persistence;

// El modelo con cifrado y el modelo sin cifrado (diseño, pruebas viejas) no comparten caché.
internal sealed class NotificationModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is NotificationDbContext notification
            ? (context.GetType(), notification.ModelProtector, designTime)
            : (context.GetType(), designTime);
}
