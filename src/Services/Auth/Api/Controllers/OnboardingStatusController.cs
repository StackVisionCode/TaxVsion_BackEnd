using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Auth.Onboarding.Application.Registration.Queries;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>PayFlow (Fase 13) — polling público del progreso de provisioning tras el submit del
/// form de registro. Anónimo, sin exponer nunca el OnboardingId.</summary>
[ApiController]
[Route("onboarding/status")]
public sealed class OnboardingStatusController(IMessageBus bus) : ControllerBase
{
    public sealed record OnboardingStatusRequest(string Token);

    /// <summary>SP-28: el token va en el cuerpo, no en la URL (no queda en logs ni en el Referer).</summary>
    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-status")]
    [RateLimitExempt("Anónimo (Fase 13) — conserva el limiter nativo onboarding-status, sin JWT que particionar.")]
    [ProducesResponseType<OnboardingStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Post([FromBody] OnboardingStatusRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<OnboardingStatusResponse>>(
            new GetOnboardingStatusQuery(request.Token),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Obsoleto (SP-28): lo usa el landing anterior. Quitar cuando el landing nuevo esté en producción.</summary>
    [HttpGet]
    [AllowAnonymous]
    [EnableRateLimiting("onboarding-status")]
    [RateLimitExempt("Anónimo (Fase 13) — conserva el limiter nativo onboarding-status, sin JWT que particionar.")]
    [ProducesResponseType<OnboardingStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] string token, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<OnboardingStatusResponse>>(new GetOnboardingStatusQuery(token), ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
