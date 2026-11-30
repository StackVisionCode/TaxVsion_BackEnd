using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.AddOns.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers;

/// <summary>
/// F10 (COM-017): add-ons públicos para el landing, sin sesión. El Gateway ya deja pasar <c>/addons/*</c> igual que
/// <c>/plans/*</c>; no es un prefijo nuevo.
/// </summary>
[ApiController]
[Route("addons")]
public sealed class PublicAddOnsController(IMessageBus bus) : ControllerBase
{
    [HttpGet("public")]
    [AllowAnonymous]
    // 60 s, como el catálogo de planes: publicar o retirar un add-on se ve en el landing en un minuto como máximo.
    [ResponseCache(Duration = 60)]
    [RateLimitExempt("Public add-on catalog for the landing page — same exemption as the public plan catalog.")]
    [ProducesResponseType<IReadOnlyList<PublicAddOnResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPublicAddOns(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PublicAddOnResponse>>>(new GetPublicAddOnsQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
