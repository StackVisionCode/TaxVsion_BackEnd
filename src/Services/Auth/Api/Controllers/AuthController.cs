using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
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
using TaxVision.Auth.Application.ServiceTokens.Commands;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.TenantDomains;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Application.Users.Queries;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

[ApiController]
[Route("auth")]
public sealed class AuthController(IMessageBus bus) : ControllerBase
{
    /// <summary>
    /// TenantId es opcional a propósito: solo se usa en Development sin subdominios
    /// reales configurados (ver EffectiveLoginTenantResolver). En cualquier entorno con
    /// EnforceHostResolution=true se ignora siempre — el TenantId autoritativo sale del
    /// Host ya resuelto por TenantHostResolutionMiddleware, nunca del cliente.
    /// </summary>
    public sealed record LoginRequest(
        string Email,
        string Password,
        string? DeviceName = null,
        string? DeviceToken = null,
        Guid? TenantId = null,
        UserAccountKind? AccountKind = null,
        string? TurnstileToken = null
    );

    [HttpPost("login")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — protegido por ILoginThrottler.GetIpRetryAfterAsync/RegisterFailureAsync, un mecanismo de dominio (Redis) completamente separado del RateLimit HTTP de esta fase; sin tenant_id/sub en el JWT pre-login, TieredRateLimitEvaluator fallaría-abierto siempre."
    )]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(
        LoginRequest request,
        [FromServices] IResolvedTenantContext tenantContext,
        [FromServices] IOptions<TenantDomainOptions> tenantDomainOptions,
        [FromServices] BotChallengeGate botGate,
        [FromServices] IRequestContext requestContext,
        CancellationToken ct
    )
    {
        // SP-27: tras 3 fallos de la cuenta o de la IP, la web manda el reto.
        var email = request.Email ?? string.Empty;
        var challenge = await botGate.CheckLoginAsync(email, request.TurnstileToken, requestContext.IpAddress, ct);
        if (challenge.IsFailure)
            return BotChallengeHttp.Refusal(challenge.Error);

        var tenantResult = EffectiveLoginTenantResolver.Resolve(
            tenantDomainOptions.Value.EnforceHostResolution,
            tenantContext.ResolvedTenantId,
            request.TenantId
        );
        if (tenantResult.IsFailure)
            return StatusCode(tenantResult.Error.ToHttpStatusCode(), tenantResult.Error);

        var command = new LoginCommand(
            tenantResult.Value,
            request.Email,
            request.Password,
            request.DeviceName,
            request.DeviceToken,
            request.AccountKind
        );
        var result = await bus.InvokeAsync<Result<LoginResponse>>(command, ct);
        if (result.IsSuccess)
            await botGate.ResetLoginFailuresAsync(email, ct);
        else if (BotChallengeHttp.CountsAsLoginFailure(result.Error))
            await botGate.RegisterLoginFailureAsync(email, requestContext.IpAddress, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Sesión única: confirma el takeover. Canjea el vale que devolvió el login cuando el usuario ya
    /// tenía una sesión activa, revoca las anteriores y emite los tokens de la nueva. Anónimo — el
    /// vale (un solo uso, TTL corto) es el portador; el login que lo emitió ya autenticó.
    /// </summary>
    public sealed record TakeoverSessionRequest(Guid Ticket, string? DeviceName = null);

    [HttpPost("session/takeover")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — el vale de takeover (Guid unguessable, un solo uso, TTL 2 min en Redis) es el secreto portador; el login que lo emitió ya pasó por ILoginThrottler. Sin JWT propio que particionar, mismo criterio que /auth/refresh."
    )]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> TakeoverSession(TakeoverSessionRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<LoginResponse>>(
            new TakeoverSessionCommand(request.Ticket, request.DeviceName),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fase 18 — ResolvedTenantId no se bindea del body: sale de IResolvedTenantContext
    /// (Host de la request, poblado por TenantHostResolutionMiddleware), igual que en Login.</summary>
    public sealed record RefreshRequest(string RefreshToken);

    [HttpPost("refresh")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — el refresh token en sí ya es el secreto portador (unguessable, host-binding en Fase 18.3); sin JWT propio que particionar. Lo acota el limiter nativo \"auth-refresh\" por IP."
    )]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType<AuthTokensResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(
        RefreshRequest request,
        [FromServices] IResolvedTenantContext tenantContext,
        CancellationToken ct
    )
    {
        var command = new RefreshAccessTokenCommand(request.RefreshToken, tenantContext.ResolvedTenantId);
        var result = await bus.InvokeAsync<Result<AuthTokensResponse>>(command, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Grant client-credentials (M2M): emite un token de servicio para un tenant. Lo usan los workers
    /// de otros servicios (p. ej. Notification → CloudStorage) sin contexto de usuario. Solo se pide
    /// contenedor→contenedor: el Gateway lo bloquea (InternalSurfaceGuardMiddleware).
    /// </summary>
    [HttpPost("service-token")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Grant M2M — anónimo por diseño (todavía no existe un JWT en el momento de la llamada, es la propia emisión); usado por los HttpClients tipados de los otros servicios por la red interna, nunca por un usuario final. El Gateway no lo expone y los fallos de credenciales se frenan por dirección con IServiceClientThrottler (Redis)."
    )]
    [ProducesResponseType<ServiceTokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ServiceToken(IssueServiceTokenCommand command, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ServiceTokenResponse>>(command, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Cierra la sesión de ese refresh token. Anónimo como el refresh: el refresh token es el secreto, y quien sale por
    /// inactividad ya no tiene un access token vigente (dura menos que la inactividad). Solo puede cortar su propia sesión.
    /// </summary>
    [HttpPost("revoke")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo — el refresh token es el secreto portador y solo corta su propia sesión; sin JWT que particionar. Lo acota el limiter nativo \"auth-refresh\" por IP."
    )]
    [EnableRateLimiting("auth-refresh")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(RevokeRefreshTokenCommand command, CancellationToken ct)
    {
        await bus.InvokeAsync<Result>(command, ct);
        return NoContent();
    }

    /// <summary>Cierra la sesión actual (revoca la familia de refresh tokens y denylista el sid).</summary>
    [HttpPost("logout")]
    [Authorize]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
        ActorType.PlatformAdmin
    )]
    [RateLimit("auth.g.session_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetSessionId(out var sessionId))
            return NoContent();

        await bus.InvokeAsync<Result>(new LogoutCommand(userId, sessionId), ct);
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
        ActorType.PlatformAdmin
    )]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("auth.f.me_read")]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<MeResponse>>(new GetMeQuery(userId, CurrentSurface()), ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ReauthenticateRequest(string Password, string? Code = null);

    /// <summary>
    /// Step-up: confirma la contraseña (y el código si hay TOTP) y devuelve un access token de la misma
    /// sesión y superficie con <c>reauth_at</c>. Lo exigen las acciones con <c>[RequireRecentAuthentication]</c>.
    /// Contraseña o código incorrectos responden 400: la sesión sigue siendo válida.
    /// </summary>
    [HttpPost("reauthenticate")]
    [Authorize]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
        ActorType.PlatformAdmin
    )]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("auth.b.reauthenticate")]
    [ProducesResponseType<ReauthenticateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reauthenticate(ReauthenticateRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetSessionId(out var sessionId))
            return Unauthorized();

        // Inv. 05: la superficie real del token (también la móvil), para no cambiar de app al elevar.
        var surface = CurrentSurface();
        var result = await bus.InvokeAsync<Result<ReauthenticateResponse>>(
            new ReauthenticateCommand(userId, sessionId, surface, request.Password, request.Code),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Bootstrap de acceso (A5): permisos efectivos, módulos del plan, las dos versiones para detectar
    /// que quedó viejo y, solo para el staff, el estado comercial de la oficina. Con esto —y nada más—
    /// el CRM arma sidebar, guards y botones, y el Portal sus áreas.
    ///
    /// <para>
    /// **Sin `[AllowSurface]` a propósito** (§R.4.1): un token del Account del Landing no obtiene el
    /// bootstrap del CRM. <c>SurfaceAuthorizationFilter</c> lo rechaza antes del handler con
    /// <c>Auth.SurfaceNotAllowed</c>.
    /// </para>
    ///
    /// Responde 304 si el <c>If-None-Match</c> coincide, así el frontend puede pedirlo en cada
    /// navegación sin costo.
    /// </summary>
    [HttpGet("me/access")]
    [Authorize]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
        ActorType.PlatformAdmin
    )]
    [RateLimit("auth.f.me_read")]
    [ProducesResponseType<MyAccessResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    public async Task<IActionResult> MyAccess(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<MyAccessResponse>>(
            new GetMyAccessQuery(userId, User.GetSurface()),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        // El ETag va siempre, también en el 304: es el contrato de revalidación. Private porque el
        // contenido es por usuario — ninguna caché compartida puede servirlo a otro.
        Response.Headers.ETag = result.Value.ETag;
        Response.Headers.CacheControl = "private, no-cache";

        if (Request.Headers.IfNoneMatch.Any(tag => tag == result.Value.ETag))
            return StatusCode(StatusCodes.Status304NotModified);

        return Ok(result.Value);
    }

    /// <summary>Debugging (Fase 7): el acceso efectivo del usuario actual — por permiso, su módulo y si
    /// es efectivo (transversal o módulo habilitado). Responde "por qué 403" sin leer logs.</summary>
    [HttpGet("me/effective-access")]
    [Authorize]
    [AllowActorTypes(
        ActorType.TenantEmployee,
        ActorType.TenantAdmin,
        ActorType.CustomerPortal,
        ActorType.PlatformAdmin
    )]
    [RateLimit("auth.f.me_read")]
    [ProducesResponseType<EffectiveAccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MyEffectiveAccess(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<EffectiveAccessResponse>>(new GetMyEffectiveAccessQuery(userId), ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>JWKS público para validadores RS256. Con HS256 devuelve un set vacío.</summary>
    [HttpGet(".well-known/jwks.json")]
    [AllowAnonymous]
    [ResponseCache(Duration = 300)]
    [RateLimitExempt(
        "Catálogo público cacheable (claves RSA de verificación, sin PII ni estado mutable) — mismo criterio que JwksController.Jwks de Signature en Fase 4.7."
    )]
    public IActionResult Jwks([FromServices] IJwksProvider jwks) => Content(jwks.GetJwksJson(), "application/json");

    // Inv. 05: superficie del token actual (también la consola) para applicationAccess.
    private SessionSurface CurrentSurface() => TokenSurface.Of(User);
}
