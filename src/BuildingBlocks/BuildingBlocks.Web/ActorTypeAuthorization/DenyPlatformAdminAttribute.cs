using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// 403 para PlatformAdmin aunque <see cref="AllowActorTypesAttribute"/> y <c>[HasPermission]</c> lo dejen pasar
/// siempre. Para acciones que solo puede hacer la oficina (revelar datos de contribuyentes). Opcional: no cambia
/// nada donde no se declara.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DenyPlatformAdminAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!context.HttpContext.User.IsPlatformAdmin())
            return;
        context.Result = new ObjectResult(AuthorizationDenial.ActorTypeNotAllowed.ToProblemDetails(context.HttpContext))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}
