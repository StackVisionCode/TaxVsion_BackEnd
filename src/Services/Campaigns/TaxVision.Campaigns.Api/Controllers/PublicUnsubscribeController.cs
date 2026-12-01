using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Unsubscribes;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// MAIL-02: baja pública del correo de campañas, sin sesión: el token opaco del enlace es la credencial y no revela
/// el correo ni la oficina. Límite por token. Abrir el enlace (GET) no da de baja: los escáneres de correo siguen
/// los GET. El POST sin cuerpo es el de un clic (RFC 8058) y siempre responde 204.
/// </summary>
[ApiController]
[Route("campaigns/public/unsubscribe/{token}")]
[AllowAnonymous]
public sealed class PublicUnsubscribeController(IMessageBus bus) : ControllerBase
{
    private const string RateLimitPolicy = "campaigns.d.unsubscribe_public";

    /// <summary>Estado del enlace para la página de la oficina. 404 si el token no existe.</summary>
    [HttpGet]
    [AllowAnonymous]
    [RateLimit(RateLimitPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<UnsubscribeStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(string token, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<UnsubscribeStatusResponse>>(new GetUnsubscribeStatusQuery(token), ct);
        return result.IsSuccess ? Ok(result.Value) : NotFound();
    }

    /// <summary>Baja de un clic desde el cliente de correo. Idempotente; 204 aunque el token no exista.</summary>
    [HttpPost]
    [AllowAnonymous]
    [RateLimit(RateLimitPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> OneClick(string token, CancellationToken ct)
    {
        await bus.InvokeAsync<Result>(new UnsubscribeEmailCommand(token, EmailUnsubscribeSource.OneClick), ct);
        return NoContent();
    }

    /// <summary>Baja confirmada desde la página de la oficina. Idempotente; 404 si el token no existe.</summary>
    [HttpPost("confirm")]
    [AllowAnonymous]
    [RateLimit(RateLimitPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Confirm(string token, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(new UnsubscribeEmailCommand(token, EmailUnsubscribeSource.Link), ct);
        return result.IsSuccess ? NoContent() : NotFound();
    }
}
