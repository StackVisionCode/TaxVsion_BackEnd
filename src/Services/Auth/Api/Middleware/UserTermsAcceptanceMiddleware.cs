using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Terms.Personal;

namespace TaxVision.Auth.Api.Middleware;

/// <summary>
/// F0-18 (D-23): bloquea (409) a la persona que no aceptó su propio texto vigente. Va después del de la oficina:
/// primero se acepta por la oficina. Sin texto publicado no bloquea a nadie.
/// </summary>
public sealed class UserTermsAcceptanceMiddleware(RequestDelegate next)
{
    public const string ErrorType = "Terms.PersonalNotAccepted";

    public async Task InvokeAsync(HttpContext context, PersonalTermsReader reader)
    {
        if (
            !TermsGateExemptions.Applies(context)
            && PersonalTermsUser.TryRead(context.User, out var person)
            && await reader.GetAsync(person.TenantId, person.UserId, person.ActorType, context.RequestAborted)
                is { Accepted: false } pending
        )
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(
                new
                {
                    type = ErrorType,
                    title = "You have not accepted the current terms for your account yet.",
                    currentVersion = pending.Current.Version,
                }
            );
            return;
        }

        await next(context);
    }
}
