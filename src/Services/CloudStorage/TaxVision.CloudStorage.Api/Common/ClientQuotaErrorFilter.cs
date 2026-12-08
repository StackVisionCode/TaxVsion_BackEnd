using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Api.Common;

/// <summary>
/// Un cliente de la oficina (o alguien sin sesión) nunca recibe el motivo de cuota: todo error de ese tipo le llega como
/// <see cref="QuotaErrors.TemporarilyUnavailable"/>. El equipo y los servicios siguen viendo el código real.
/// </summary>
public sealed class ClientQuotaErrorFilter : IAlwaysRunResultFilter, IExceptionFilter
{
    private static readonly HashSet<string> OfficeOnlyCodes =
    [
        QuotaErrors.Exceeded.Code,
        QuotaErrors.Suspended.Code,
        QuotaErrors.NotProvisioned.Code,
    ];

    private static readonly HashSet<string> OfficeActors = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(ActorType.TenantEmployee),
        nameof(ActorType.TenantAdmin),
        nameof(ActorType.PlatformAdmin),
        nameof(ActorType.Service),
    };

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (
            context.Result is ObjectResult { Value: Error error }
            && OfficeOnlyCodes.Contains(error.Code)
            && IsClient(context.HttpContext)
        )
            context.Result = Neutral();
    }

    public void OnResultExecuted(ResultExecutedContext context) { }

    // Dos subidas a la vez: la que pierde el cupo sale como ConflictException al guardar.
    public void OnException(ExceptionContext context)
    {
        if (
            context.Exception is not ConflictException conflict
            || !OfficeOnlyCodes.Contains(conflict.Code)
            || !IsClient(context.HttpContext)
        )
            return;

        context.Result = Neutral();
        context.ExceptionHandled = true;
    }

    private static bool IsClient(HttpContext http) =>
        http.User.FindFirst("actor_type")?.Value is not { } actorType || !OfficeActors.Contains(actorType);

    private static ObjectResult Neutral() =>
        new(QuotaErrors.TemporarilyUnavailable) { StatusCode = StatusCodes.Status409Conflict };
}
