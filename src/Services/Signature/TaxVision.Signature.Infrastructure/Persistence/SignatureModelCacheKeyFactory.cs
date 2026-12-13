using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TaxVision.Signature.Infrastructure.Persistence;

// El modelo con cifrado y el modelo sin cifrado (diseño, pruebas viejas) no comparten caché.
internal sealed class SignatureModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is SignatureDbContext signature
            ? (context.GetType(), signature.ModelProtector, designTime)
            : (context.GetType(), designTime);
}
