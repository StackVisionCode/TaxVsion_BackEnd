using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Common;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>SP-27: la web pide aquí la clave pública del reto (Turnstile) para el alta, el login y el olvido.</summary>
[ApiController]
[Route("auth/bot-challenge")]
public sealed class BotChallengeController(BotChallengeGate gate) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    [RateLimitExempt("Anónimo y sin datos: solo devuelve si el reto está encendido y su clave pública.")]
    [ProducesResponseType<BotChallengeInfo>(StatusCodes.Status200OK)]
    public IActionResult Get() => Ok(gate.Describe());
}
