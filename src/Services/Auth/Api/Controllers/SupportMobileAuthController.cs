using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Mfa.Commands;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.TenantDomains;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// App de soporte de plataforma: el login clásico (clave, bloqueo por cuenta y MFA) contra el tenant del host, con
/// superficie <see cref="SessionSurface.SupportMobile"/> propia. Sin lógica: cada acción es un mensaje.
/// </summary>
[ApiController]
[Route("auth/mobile/support")]
public sealed class SupportMobileAuthController(IMessageBus bus) : ControllerBase
{
    public sealed record SupportLoginRequest(
        string Email,
        string Password,
        string? DeviceName = null,
        string? DeviceToken = null,
        Guid? TenantId = null
    );

    [HttpPost("login")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo; el freno es ILoginThrottler por IP y el bloqueo por cuenta del login clásico, más PreAuthByIp en el Gateway."
    )]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(
        SupportLoginRequest request,
        [FromServices] IResolvedTenantContext tenantContext,
        [FromServices] IOptions<TenantDomainOptions> tenantDomainOptions,
        CancellationToken ct
    )
    {
        var tenant = EffectiveLoginTenantResolver.Resolve(
            tenantDomainOptions.Value.EnforceHostResolution,
            tenantContext.ResolvedTenantId,
            request.TenantId
        );
        if (tenant.IsFailure)
            return StatusCode(tenant.Error.ToHttpStatusCode(), tenant.Error);

        return ToActionResult(
            await bus.InvokeAsync<Result<LoginResponse>>(
                new LoginCommand(
                    tenant.Value,
                    request.Email,
                    request.Password,
                    request.DeviceName,
                    request.DeviceToken,
                    UserAccountKind.Staff,
                    SessionSurface.SupportMobile
                ),
                ct
            )
        );
    }

    public sealed record SupportMfaVerifyRequest(
        string LoginTicket,
        string? Code = null,
        string? RecoveryCode = null,
        bool RememberDevice = false,
        string? DeviceName = null
    );

    /// <summary>Paso 2 del login: el código del desafío, que solo se cumple en la superficie de soporte.</summary>
    [HttpPost("mfa/verify")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo (identificado por LoginTicket); VerifyMfaChallengeHandler limita intentos por desafío y el Gateway aplica PreAuthByIp."
    )]
    [ProducesResponseType<MfaVerifyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyMfa(SupportMfaVerifyRequest request, CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<MfaVerifyResponse>>(
                new VerifyMfaChallengeCommand(
                    request.LoginTicket,
                    request.Code,
                    request.RecoveryCode,
                    request.RememberDevice,
                    request.DeviceName,
                    SessionSurface.SupportMobile
                ),
                ct
            )
        );

    /// <summary>Renueva solo la cadena de la app de soporte.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [RateLimitExempt("El refresh token opaco es el secreto portador y el limitador auth-refresh acota por IP.")]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType<AuthTokensResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(MobileAuthController.MobileRefreshRequest request, CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<AuthTokensResponse>>(
                new RefreshAccessTokenCommand(
                    request.RefreshToken,
                    ResolvedTenantId: null,
                    SessionSurface.SupportMobile
                ),
                ct
            )
        );

    /// <summary>El operador confirmó cerrar su otra sesión de la app de soporte. La consola web no se toca.</summary>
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
                new TakeoverSessionCommand(request.Ticket, request.DeviceName, SessionSurface.SupportMobile),
                ct
            )
        );

    private ObjectResult ToActionResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
