using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.CentralLogin.Commands;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Login central multi-tenant (app.taxoffix.io). A diferencia de <see cref="AuthController"/>, es
/// cross-tenant a propósito: no resuelve un tenant del Host — autentica el email contra TODAS sus
/// oficinas. Flujo: discover-login (password) → [selector/MFA → handoff] → el frontend redirige al
/// subdominio y canjea el vale con from-ticket.
/// </summary>
[ApiController]
[Route("auth")]
public sealed class CentralLoginController(IMessageBus bus) : ControllerBase
{
    public sealed record DiscoverLoginRequest(
        string Email,
        string Password,
        string? DeviceName = null,
        UserAccountKind? AccountKind = null,
        string? DeviceToken = null,
        SessionSurface Surface = SessionSurface.Workspace,
        string? TurnstileToken = null
    );

    /// <summary>Paso 1: password contra cada oficina. Devuelve vale directo (1 oficina, sin MFA) o selector.</summary>
    [HttpPost("discover-login")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo y cross-tenant — sin JWT ni tenant que particionar, TieredRateLimitEvaluator fallaría-abierto; el freno real es ILoginThrottler por IP (Redis), igual que AuthController.Login."
    )]
    [ProducesResponseType<DiscoverLoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> DiscoverLogin(
        DiscoverLoginRequest request,
        [FromServices] BotChallengeGate botGate,
        [FromServices] IRequestContext requestContext,
        CancellationToken ct
    )
    {
        // Puerta web: CRM/portal o Account. Las apps tienen sus propias rutas en /auth/mobile.
        if (request.Surface is not (SessionSurface.Workspace or SessionSurface.Account))
            return BadRequest(new Error("Auth.SurfaceNotSupported", "This sign-in does not support that surface."));

        // SP-27: tras 3 fallos de la cuenta o de la IP, la web manda el reto.
        var email = request.Email ?? string.Empty;
        var challenge = await botGate.CheckLoginAsync(email, request.TurnstileToken, requestContext.IpAddress, ct);
        if (challenge.IsFailure)
            return BotChallengeHttp.Refusal(challenge.Error);

        var command = new DiscoverLoginCommand(
            request.Email,
            request.Password,
            request.DeviceName,
            request.AccountKind,
            request.DeviceToken,
            request.Surface
        );
        var result = await bus.InvokeAsync<Result<DiscoverLoginResponse>>(command, ct);
        if (result.IsSuccess)
            await botGate.ResetLoginFailuresAsync(email, ct);
        else if (BotChallengeHttp.CountsAsLoginFailure(result.Error))
            await botGate.RegisterLoginFailureAsync(email, requestContext.IpAddress, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record HandoffRequest(
        Guid DiscoverySessionRef,
        Guid ChosenTenantId,
        string? MfaCode = null,
        UserAccountKind? AccountKind = null,
        bool RememberDevice = false
    );

    /// <summary>Paso 2 (solo con selector/MFA): elige oficina, resuelve MFA y emite el vale.</summary>
    [HttpPost("session/handoff")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — el password ya se validó en discover-login; acá solo se elige entre oficinas ya autenticadas (ref de sesión unguessable, TTL corto) y se resuelve MFA. Sin JWT que particionar."
    )]
    [ProducesResponseType<HandoffTicketView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Handoff(HandoffRequest request, CancellationToken ct)
    {
        var command = new IssueHandoffTicketCommand(
            request.DiscoverySessionRef,
            request.ChosenTenantId,
            request.MfaCode,
            request.AccountKind,
            request.RememberDevice
        );
        var result = await bus.InvokeAsync<Result<HandoffTicketView>>(command, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record FromTicketRequest(Guid Ticket, string? DeviceName = null);

    /// <summary>Paso 3 (en el subdominio destino): canjea el vale de un solo uso por tokens de sesión.</summary>
    [HttpPost("session/from-ticket")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — el vale de handoff es el secreto portador (unguessable, un solo uso vía GETDEL, TTL 60s); sin JWT propio que particionar, mismo criterio que AuthController.Refresh."
    )]
    [ProducesResponseType<HandoffSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> FromTicket(FromTicketRequest request, CancellationToken ct)
    {
        var command = new ExchangeHandoffTicketCommand(request.Ticket, request.DeviceName);
        var result = await bus.InvokeAsync<Result<HandoffSessionResponse>>(command, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
