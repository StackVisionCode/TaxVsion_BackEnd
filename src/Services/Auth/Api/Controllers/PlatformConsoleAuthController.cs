using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Mfa.Commands;
using TaxVision.Auth.Application.PlatformConsole;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// V2-F4-L01: login de la consola de plataforma. Solo el operador del tenant de plataforma, con superficie
/// <see cref="SessionSurface.PlatformConsole"/> y MFA siempre obligatoria. Errores genéricos: nunca dice si la cuenta
/// existe. Sin lógica: cada acción es un mensaje.
/// </summary>
[ApiController]
[Route("auth/platform/console")]
public sealed class PlatformConsoleAuthController(
    IMessageBus bus,
    IOptions<RefreshTokenOptions>? refreshOptions = null,
    IMfaRepository? mfaPolicies = null
) : ControllerBase
{
    /// <summary>
    /// El refresh de la consola viaja en una cookie HttpOnly (Secure, SameSite=Strict, solo este host): un script
    /// inyectado en la consola no lo puede leer. El cuerpo de la respuesta ya no lo trae.
    /// </summary>
    public const string RefreshCookie = "__Host-taxoffix-console-refresh";

    /// <summary>Dispositivo recordado tras el MFA (como mucho una semana): HttpOnly como el refresh.</summary>
    public const string DeviceCookie = "__Host-taxoffix-console-device";

    public sealed record ConsoleLoginRequest(
        string Email,
        string Password,
        string? DeviceName = null,
        string? DeviceToken = null
    );

    /// <summary>
    /// Respuesta del login. Si falta enrolar el autenticador, <see cref="EnrollmentToken"/> lleva el token restringido
    /// (solo sirve para enrolar o salir) y <see cref="Tokens"/> va vacío.
    /// </summary>
    public sealed record ConsoleLoginResponse(
        bool MfaRequired,
        bool MfaSetupRequired,
        string? LoginTicket,
        string? EnrollmentToken,
        string[]? MfaMethods,
        int? TicketExpiresInSeconds,
        AuthTokensResponse? Tokens,
        bool TakeoverRequired = false,
        string? TakeoverTicket = null,
        int? TakeoverTicketExpiresInSeconds = null,
        bool PasswordChangeRequired = false,
        // Días que ofrece "Remember this device" en el desafío MFA; 0 = no se ofrece.
        int TrustedDeviceDays = 0
    )
    {
        public static ConsoleLoginResponse From(LoginResponse login)
        {
            // Token de enrolamiento: ni refresh ni acceso a nada más.
            var enrolling = login.MfaSetupRequired && !login.PasswordChangeRequired && login.Tokens is not null;
            return new ConsoleLoginResponse(
                login.MfaRequired,
                login.MfaSetupRequired,
                login.LoginTicket,
                enrolling ? login.Tokens!.AccessToken : null,
                login.MfaMethods,
                login.TicketExpiresInSeconds,
                enrolling ? null : login.Tokens,
                login.TakeoverRequired,
                login.TakeoverTicket,
                login.TakeoverTicketExpiresInSeconds,
                login.PasswordChangeRequired
            );
        }
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo; el freno es ILoginThrottler por IP y el bloqueo por cuenta del login clásico, más PreAuthByIp en el Gateway."
    )]
    [ProducesResponseType<ConsoleLoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(ConsoleLoginRequest request, CancellationToken ct)
    {
        var deviceToken = request.DeviceToken ?? Request?.Cookies[DeviceCookie];
        var result = await bus.InvokeAsync<Result<LoginResponse>>(
            new LoginCommand(
                PlatformTenant.Id,
                request.Email,
                request.Password,
                request.DeviceName,
                string.IsNullOrWhiteSpace(deviceToken) ? null : deviceToken,
                UserAccountKind.Staff,
                SessionSurface.PlatformConsole
            ),
            ct
        );
        var answer = ToLoginResult(result);
        if (result.IsSuccess && result.Value.MfaRequired && answer.Value is ConsoleLoginResponse challenge)
            answer.Value = challenge with { TrustedDeviceDays = await TrustedDeviceDaysAsync(ct) };
        return answer;
    }

    // Días de la política MFA de plataforma, con el tope de una semana de los operadores.
    private async Task<int> TrustedDeviceDaysAsync(CancellationToken ct)
    {
        if (mfaPolicies is null)
            return 0;
        var policy = PlatformMfaPolicyView.From(await mfaPolicies.GetPolicyAsync(PlatformTenant.Id, ct));
        return PlatformTrustedDevice.DaysFor(PlatformTenant.Id, policy.TrustedDeviceDays);
    }

    public sealed record ConsoleMfaVerifyRequest(
        string LoginTicket,
        string? Code = null,
        string? RecoveryCode = null,
        bool RememberDevice = false,
        string? DeviceName = null
    );

    /// <summary>Paso 2 del login: el desafío solo se cumple en la superficie de la consola.</summary>
    [HttpPost("mfa/verify")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo (identificado por LoginTicket); VerifyMfaChallengeHandler limita intentos por desafío y el Gateway aplica PreAuthByIp."
    )]
    [ProducesResponseType<MfaVerifyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyMfa(ConsoleMfaVerifyRequest request, CancellationToken ct) =>
        ToMfaResult(
            await bus.InvokeAsync<Result<MfaVerifyResponse>>(
                new VerifyMfaChallengeCommand(
                    request.LoginTicket,
                    request.Code,
                    request.RecoveryCode,
                    request.RememberDevice,
                    request.DeviceName,
                    SessionSurface.PlatformConsole
                ),
                ct
            )
        );

    public sealed record ConsoleMfaEnrollRequest(string? Code);

    public sealed record ConsoleMfaEnrollResponse(
        string? Secret,
        string? OtpAuthUri,
        AuthTokensResponse? Tokens,
        IReadOnlyList<string>? RecoveryCodes
    );

    /// <summary>
    /// Enrolamiento con el token de enrolamiento de la consola (Bearer). Sin código arranca el autenticador; con código
    /// lo confirma y entrega la sesión completa de la consola en la misma sesión.
    /// </summary>
    [HttpPost("mfa/enroll")]
    [Authorize]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("auth.g.mfa_manage")]
    [ProducesResponseType<ConsoleMfaEnrollResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> EnrollMfa(ConsoleMfaEnrollRequest request, CancellationToken ct)
    {
        if (
            !MfaEnrollmentToken.IsPending(User)
            || TokenSurface.Of(User) != SessionSurface.PlatformConsole
            || !User.TryGetUserId(out var userId)
            || !User.TryGetSessionId(out var sessionId)
        )
            return StatusCode(StatusCodes.Status403Forbidden, EnrollmentForbidden);

        if (string.IsNullOrWhiteSpace(request.Code))
        {
            var setup = await bus.InvokeAsync<Result<SetupTotpResponse>>(new SetupTotpCommand(userId), ct);
            return setup.IsSuccess
                ? Ok(new ConsoleMfaEnrollResponse(setup.Value.Secret, setup.Value.OtpAuthUri, null, null))
                : StatusCode(setup.Error.ToHttpStatusCode(), setup.Error);
        }

        var confirmed = await bus.InvokeAsync<Result<ConfirmTotpResponse>>(
            new ConfirmTotpCommand(userId, request.Code),
            ct
        );
        if (confirmed.IsFailure)
            return StatusCode(confirmed.Error.ToHttpStatusCode(), confirmed.Error);

        var tokens = await bus.InvokeAsync<Result<AuthTokensResponse>>(
            new CompletePlatformConsoleEnrollmentCommand(userId, sessionId),
            ct
        );
        return tokens.IsSuccess
            ? Ok(
                new ConsoleMfaEnrollResponse(
                    null,
                    null,
                    KeepRefreshInCookie(tokens.Value),
                    confirmed.Value.RecoveryCodes
                )
            )
            : StatusCode(tokens.Error.ToHttpStatusCode(), tokens.Error);
    }

    public sealed record ConsoleRefreshRequest(string? RefreshToken = null);

    /// <summary>Renueva solo la cadena de la consola. El refresh sale de la cookie; el cuerpo queda para la consola vieja.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [RateLimitExempt("El refresh token opaco es el secreto portador y el limitador auth-refresh acota por IP.")]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType<AuthTokensResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(ConsoleRefreshRequest? request, CancellationToken ct)
    {
        var refreshToken = Request?.Cookies[RefreshCookie] is { Length: > 0 } fromCookie
            ? fromCookie
            : request?.RefreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken))
            return StatusCode(StatusCodes.Status401Unauthorized, NoRefresh);

        var result = await bus.InvokeAsync<Result<AuthTokensResponse>>(
            new RefreshAccessTokenCommand(refreshToken, ResolvedTenantId: null, SessionSurface.PlatformConsole),
            ct
        );
        if (result.IsFailure)
            ForgetRefreshCookie();
        return ToTokensResult(result);
    }

    private static readonly Error NoRefresh = new("Auth.InvalidRefreshToken", "Your session has ended. Sign in again.");

    public sealed record ConsoleTakeoverRequest(Guid Ticket, string? DeviceName = null);

    /// <summary>El operador confirmó cerrar su otra sesión web. Solo canjea vales emitidos por la consola.</summary>
    [HttpPost("session/takeover")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo: el vale de takeover (Guid, un solo uso, TTL 2 min) es el secreto portador y lo emitió un login que ya pasó por ILoginThrottler."
    )]
    [ProducesResponseType<ConsoleLoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Takeover(ConsoleTakeoverRequest request, CancellationToken ct) =>
        ToLoginResult(
            await bus.InvokeAsync<Result<LoginResponse>>(
                new TakeoverSessionCommand(request.Ticket, request.DeviceName, SessionSurface.PlatformConsole),
                ct
            )
        );

    /// <summary>Cierra la sesión actual. Sirve también con el token de enrolamiento.</summary>
    [HttpPost("logout")]
    [Authorize]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("auth.g.session_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        ForgetRefreshCookie();
        if (!User.TryGetUserId(out var userId) || !User.TryGetSessionId(out var sessionId))
            return NoContent();

        await bus.InvokeAsync<Result>(new LogoutCommand(userId, sessionId), ct);
        return NoContent();
    }

    private static readonly Error EnrollmentForbidden = new(
        MfaEnrollmentToken.ErrorCode,
        "This action needs the console enrollment session."
    );

    private ObjectResult ToLoginResult(Result<LoginResponse> result)
    {
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
        var response = ConsoleLoginResponse.From(result.Value);
        return Ok(response with { Tokens = KeepRefreshInCookie(response.Tokens) });
    }

    private ObjectResult ToActionResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

    private ObjectResult ToTokensResult(Result<AuthTokensResponse> result) =>
        result.IsSuccess
            ? Ok(KeepRefreshInCookie(result.Value))
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

    private ObjectResult ToMfaResult(Result<MfaVerifyResponse> result) =>
        result.IsSuccess
            ? Ok(result.Value with { Tokens = KeepRefreshInCookie(result.Value.Tokens) })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

    // Guarda el refresh (y el dispositivo recordado) en cookies y los quita del cuerpo.
    private AuthTokensResponse? KeepRefreshInCookie(AuthTokensResponse? tokens)
    {
        if (tokens is null || Response is null)
            return tokens;
        if (!string.IsNullOrEmpty(tokens.DeviceToken))
        {
            Response.Cookies.Append(
                DeviceCookie,
                tokens.DeviceToken,
                new CookieOptions
                {
                    HttpOnly = true,
                    Secure = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                    IsEssential = true,
                    MaxAge = TimeSpan.FromDays(PlatformTrustedDevice.MaxDays),
                }
            );
            tokens = tokens with { DeviceToken = null };
        }
        if (string.IsNullOrEmpty(tokens.RefreshToken))
            return tokens;
        Response.Cookies.Append(
            RefreshCookie,
            tokens.RefreshToken,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true,
                MaxAge = TimeSpan.FromDays(refreshOptions?.Value.ExpirationDays ?? 30),
            }
        );
        return tokens with { RefreshToken = string.Empty };
    }

    private void ForgetRefreshCookie() =>
        Response?.Cookies.Delete(
            RefreshCookie,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
            }
        );
}
