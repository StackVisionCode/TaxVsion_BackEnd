using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace TaxVision.Postmaster.Api.Authorization;

/// <summary>
/// Basta con uno de los permisos (apilar varios <c>[HasPermission]</c> los exigiría todos). Mismo 403 que
/// <c>[HasPermission]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class OperatorHasPermissionAttribute(params string[] permissions) : Attribute, IAsyncAuthorizationFilter
{
    public IReadOnlyList<string> Permissions { get; } = permissions;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var services = context.HttpContext.RequestServices;
        var source = services.GetRequiredService<IUserPermissionsSource>();
        var metrics = services.GetRequiredService<AuthorizationMetrics>();
        foreach (var permission in Permissions)
        {
            if (
                !await source.HasPermissionAsync(
                    context.HttpContext.User,
                    permission,
                    context.HttpContext.RequestAborted
                )
            )
                continue;
            metrics.RecordDecision(true, "1");
            return;
        }

        metrics.RecordDecision(false, "1");
        var denial = AuthorizationDenial.ForPermission(string.Join("|", Permissions));
        denial.Record(context.HttpContext);
        context.Result = new ObjectResult(denial.ToProblemDetails(context.HttpContext))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}
