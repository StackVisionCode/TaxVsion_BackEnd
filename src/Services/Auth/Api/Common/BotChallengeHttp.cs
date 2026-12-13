using BuildingBlocks.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Common;

namespace TaxVision.Auth.Api.Common;

/// <summary>SP-27: respuesta HTTP del reto anti-bots. Falta o no vale → 400; Cloudflare caído → 503.</summary>
public static class BotChallengeHttp
{
    public static ObjectResult Refusal(Error error) =>
        new(error)
        {
            StatusCode =
                error == BotChallengeGate.Unavailable
                    ? StatusCodes.Status503ServiceUnavailable
                    : StatusCodes.Status400BadRequest,
        };

    /// <summary>Fallos que cuentan para encender el reto en el login.</summary>
    public static bool CountsAsLoginFailure(Error error) => error.Code is "Auth.Invalid" or "Auth.LockedOut";
}
