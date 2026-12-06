using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Auth.Application.CentralLogin.Commands;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.RefreshTokens;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// App móvil del CRM (staff de la oficina): el mismo login de dos vueltas de la app del cliente, con cuentas de staff
/// y superficie <see cref="SessionSurface.CrmMobile"/> propia. Sin lógica: cada acción es un mensaje.
/// </summary>
[ApiController]
[Route("auth/mobile/crm")]
public sealed class CrmMobileAuthController(IMessageBus bus) : ControllerBase
{
    /// <summary>Primera vuelta: email + password y el selector de oficinas. Segunda: oficina (+ código MFA).</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo y cross-tenant; el freno es ILoginThrottler por IP y por email (Redis), más PreAuthByIp en el Gateway."
    )]
    [ProducesResponseType<MobileSignInResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(MobileSignInCommand request, CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<MobileSignInResponse>>(request with { Surface = SessionSurface.CrmMobile }, ct)
        );

    /// <summary>Renueva solo la cadena de la app del CRM.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [RateLimitExempt("El refresh token opaco es el secreto portador y el limitador auth-refresh acota por IP.")]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType<AuthTokensResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(MobileAuthController.MobileRefreshRequest request, CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<AuthTokensResponse>>(
                new RefreshAccessTokenCommand(request.RefreshToken, ResolvedTenantId: null, SessionSurface.CrmMobile),
                ct
            )
        );

    /// <summary>El empleado confirmó cerrar su otra sesión de la app del CRM. El CRM web no se toca.</summary>
    [HttpPost("session/takeover")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo: el vale de takeover (Guid, un solo uso, TTL 2 min) es el secreto portador y lo emitió un login que ya pasó por ILoginThrottler."
    )]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Takeover(
        MobileAuthController.MobileTakeoverRequest request,
        CancellationToken ct
    ) =>
        ToActionResult(
            await bus.InvokeAsync<Result<LoginResponse>>(
                new TakeoverSessionCommand(request.Ticket, request.DeviceName, SessionSurface.CrmMobile),
                ct
            )
        );

    private ObjectResult ToActionResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
