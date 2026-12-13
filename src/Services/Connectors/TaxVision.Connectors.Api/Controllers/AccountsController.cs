using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Connectors.Api.Requests;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Watch;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

[ApiController]
[Route("connectors")]
public sealed class AccountsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    // Conectar el buzón de OFICINA exige AccountsWrite (admin); el PERSONAL, connect_own o write. Además, el
    // módulo email (PB-03): misma decisión de módulo que [HasPermission].
    private async Task<bool> CanConnectAsync(bool asOffice, CancellationToken ct)
    {
        if (await HasAsync(ConnectorsPermissions.AccountsWrite, requireModule: true, ct))
            return true;
        return !asOffice && await HasAsync(ConnectorsPermissions.AccountsConnectOwn, requireModule: true, ct);
    }

    // Ver el buzón de oficina: office.read (o write, que lo incluye). Sin él, el empleado solo ve su personal.
    private async Task<bool> CanSeeOfficeAsync(CancellationToken ct) =>
        await permissions.HasPermissionAsync(User, ConnectorsPermissions.AccountsOfficeRead, ct)
        || await permissions.HasPermissionAsync(User, ConnectorsPermissions.AccountsWrite, ct);

    // Administrar (disconnect/reauth): oficina → write (admin); personal → su dueño con connect_own, o write.
    // Reautorizar exige el módulo email; desconectar no (operación de salida).
    private async Task<bool> CanManageAsync(
        AccountOwnership account,
        Guid callerUserId,
        bool requireModule,
        CancellationToken ct
    )
    {
        if (await HasAsync(ConnectorsPermissions.AccountsWrite, requireModule, ct))
            return true;
        return !account.IsOffice
            && account.OwnerUserId == callerUserId
            && await HasAsync(ConnectorsPermissions.AccountsConnectOwn, requireModule, ct);
    }

    private Task<bool> HasAsync(string permission, bool requireModule, CancellationToken ct) =>
        requireModule
            ? permissions.HasPermissionAndModuleAsync(HttpContext, permission, ct)
            : permissions.HasPermissionAsync(User, permission, ct);

    /// <summary>
    /// Arranca el flujo de conectar cuenta (D3 §12.4) — el frontend redirige el navegador a
    /// <c>AuthorizationUrl</c>, no hace un fetch normal (el consentimiento vive en Google/Microsoft).
    /// </summary>
    [HttpPost("accounts")]
    [Authorize]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.g.accounts_manage")]
    public async Task<IActionResult> Initiate([FromBody] InitiateOAuthConnectRequest body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();
        if (!await CanConnectAsync(body.AsOffice, ct))
            return Forbid();
        User.TryGetEmail(out var initiatorEmail);

        // A dónde devolver el navegador: el origen que mandó el frontend, o el header Origin de respaldo.
        // El handler lo valida; uno inválido en el cuerpo se rechaza y en el header se ignora.
        var fromHeader = string.IsNullOrWhiteSpace(body.ReturnUrl);
        var returnOrigin = fromHeader ? NullIfEmpty(Request.Headers.Origin.ToString()) : body.ReturnUrl;

        var result = await bus.InvokeAsync<Result<InitiateOAuthConnectResult>>(
            new InitiateOAuthConnectCommand(
                tenantId,
                body.ProviderCode,
                userId,
                initiatorEmail,
                returnOrigin,
                body.AsOffice,
                User.IsPlatformAdmin(),
                fromHeader
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// Conecta una cuenta manual IMAP+SMTP (D3 Compose §8) — a diferencia de <see cref="Initiate"/>, acá no
    /// hay redirección: el frontend manda host/puerto/usuario/contraseña directo y esta acción valida
    /// conectividad real contra ambos servidores antes de persistir nada.
    /// </summary>
    [HttpPost("accounts/manual")]
    [Authorize]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.i.accounts_manual_connect")]
    public async Task<IActionResult> ConnectManual([FromBody] ConnectManualAccountRequest body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();
        if (!await CanConnectAsync(body.AsOffice, ct))
            return Forbid();
        User.TryGetEmail(out var initiatorEmail);

        var result = await bus.InvokeAsync<Result<ConnectManualAccountResult>>(
            new ConnectManualAccountCommand(
                tenantId,
                userId,
                initiatorEmail,
                body.EmailAddress,
                body.DisplayName,
                body.ImapHost,
                body.ImapPort,
                body.ImapUseSsl,
                body.ImapUsername,
                body.ImapPassword,
                body.SmtpHost,
                body.SmtpPort,
                body.SmtpUseStartTls,
                body.SmtpUsername,
                body.SmtpPassword,
                body.AsOffice,
                User.IsPlatformAdmin()
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        // Iniciador retirado/suspendido durante la prueba de conexión: es un rechazo de acceso, no un 400.
        // Tope de buzones (COM-011): conflicto con el estado de la oficina, 409.
        var status = result.Error.Code switch
        {
            ConnectInitiatorGuard.InactiveCode => StatusCodes.Status403Forbidden,
            MailboxCapacity.LimitReachedCode => StatusCodes.Status409Conflict,
            _ => result.Error.ToHttpStatusCode(),
        };
        return StatusCode(status, result.Error);
    }

    /// <summary>
    /// "Test connection" del alta manual: prueba IMAP y SMTP por separado sin guardar nada. 200 con el
    /// resultado de cada uno (un fallo de servidor NO es un error HTTP: es la respuesta que se pidió).
    /// </summary>
    [HttpPost("accounts/manual/test")]
    [Authorize]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.i.accounts_manual_test")]
    public async Task<IActionResult> TestManual([FromBody] ConnectManualAccountRequest body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out _) || !User.TryGetUserId(out _))
            return Forbid();
        if (!await CanConnectAsync(body.AsOffice, ct))
            return Forbid();
        User.TryGetEmail(out var initiatorEmail);

        var result = await bus.InvokeAsync<Result<TestManualConnectionResult>>(
            new TestManualConnectionQuery(
                body.EmailAddress,
                initiatorEmail,
                body.AsOffice,
                body.ImapHost,
                body.ImapPort,
                body.ImapUseSsl,
                body.ImapUsername,
                body.ImapPassword,
                body.SmtpHost,
                body.SmtpPort,
                body.SmtpUseStartTls,
                body.SmtpUsername,
                body.SmtpPassword
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("accounts")]
    [HasPermission(ConnectorsPermissions.AccountsRead)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.f.accounts_read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var accounts = await bus.InvokeAsync<IReadOnlyList<TenantEmailAccountDto>>(
            new ListTenantEmailAccountsQuery(tenantId, userId, await CanSeeOfficeAsync(ct)),
            ct
        );
        return Ok(accounts);
    }

    [HttpGet("accounts/{id:guid}")]
    [HasPermission(ConnectorsPermissions.AccountsRead)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.f.accounts_read")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<TenantEmailAccountDto>>(
            new GetTenantEmailAccountQuery(tenantId, id, userId, await CanSeeOfficeAsync(ct)),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /connectors/offboarding-impact/{userId} ----------
    // Pre-flight (punto 3.2): buzones personales a desconectar y buzones de oficina que conectó la persona.
    [HttpGet("offboarding-impact/{userId:guid}")]
    [HasPermission(UserManagementPermissions.UsersManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<OffboardingImpactResponse>(StatusCodes.Status200OK)]
    public Task<IActionResult> OffboardingImpact(Guid userId, CancellationToken ct) =>
        OffboardingImpactFor(userId, email: null, ct);

    // ---------- POST /connectors/offboarding-impact/{userId} ----------
    // Igual, sumando los de oficina con su dirección. El email va en el cuerpo: en la URL quedaría en los logs.
    [HttpPost("offboarding-impact/{userId:guid}")]
    [HasPermission(UserManagementPermissions.UsersManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<OffboardingImpactResponse>(StatusCodes.Status200OK)]
    public Task<IActionResult> OffboardingImpactByEmail(
        Guid userId,
        [FromBody] OffboardingImpactRequest body,
        CancellationToken ct
    ) => OffboardingImpactFor(userId, body.Email, ct);

    private async Task<IActionResult> OffboardingImpactFor(Guid userId, string? email, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<OffboardingImpactResponse>(
            new OffboardingImpactQuery(tenantId, userId, email),
            ct
        );
        return Ok(result);
    }

    public sealed record OffboardingImpactRequest(string? Email);

    /// <summary>
    /// Desconecta la cuenta (D3 §12.4/12.8). Para Graph esto es solo del lado de TaxVision — el
    /// consentimiento en Microsoft sigue vivo hasta que el usuario lo revoque él mismo desde
    /// myaccount.microsoft.com/consents (Graph no expone una API de revocación equivalente).
    /// </summary>
    [HttpDelete("accounts/{id:guid}")]
    [Authorize]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.g.accounts_manage")]
    public async Task<IActionResult> Disconnect(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var ownership = await bus.InvokeAsync<Result<AccountOwnership>>(
            new ResolveAccountOwnershipQuery(tenantId, id),
            ct
        );
        if (ownership.IsFailure)
            return StatusCode(ownership.Error.ToHttpStatusCode(), ownership.Error);
        if (!await CanManageAsync(ownership.Value, userId, requireModule: false, ct))
            return Forbid();

        var result = await bus.InvokeAsync<Result>(new DisconnectAccountCommand(tenantId, id, userId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// SCR-PC: la oficina elige su buzón de envío (tarjeta «Sending»). Solo un buzón de oficina activo de la oficina del
    /// token; uno personal responde 409 <c>Connectors.DefaultSenderMustBeOfficeMailbox</c>.
    /// </summary>
    [HttpPut("accounts/{id:guid}/default-sender")]
    [HasPermission(ConnectorsPermissions.AccountsWrite)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
    [RateLimit("connectors.g.accounts_manage")]
    public async Task<IActionResult> SetDefaultSender(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<DefaultSenderResult>>(new SetDefaultSenderCommand(tenantId, id), ct);
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error.Code == "Connectors.DefaultSenderMustBeOfficeMailbox"
            ? Conflict(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>SCR-PC: tope diario de correos automáticos por buzón (lo fija PlatformAdmin; por defecto 500).</summary>
    [HttpGet("accounts/sending-cap")]
    [HasPermission(ConnectorsPermissions.AccountsRead)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.f.accounts_read")]
    public async Task<IActionResult> SendingCap(CancellationToken ct) =>
        Ok(new { automatedDailyCap = await bus.InvokeAsync<int>(new GetAutomatedSendingCapQuery(), ct) });

    /// <summary>
    /// Fallback de admin-consent para Graph (D3 §12.6) — solo cuando el connect normal falló con
    /// AADSTS90094/consent_required. Un admin del tenant de Microsoft visita <c>Url</c> para otorgar
    /// consentimiento a nivel organización; la mayoría de los tenants nunca lo necesita.
    /// </summary>
    [HttpGet("accounts/admin-consent-url")]
    [HasPermission(ConnectorsPermissions.AccountsWrite)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.g.accounts_manage")]
    public async Task<IActionResult> AdminConsentUrl(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var result = await bus.InvokeAsync<InitiateAdminConsentResult>(
            new InitiateAdminConsentCommand(tenantId, userId, NullIfEmpty(Request.Headers.Origin.ToString())),
            ct
        );
        return Ok(result);
    }

    /// <summary>
    /// Reintenta el setup de watch/subscription de una cuenta (Fase 6) — vía manual tras
    /// TenantEmailAccount.Status == Error (renewal agotó reintentos, o el OAuth grant se revalidó
    /// fuera de banda). Mismo comando que el connect inicial (SetupWatchCommand): la invariante de
    /// TenantEmailAccount.Activate ya rechaza limpio si la cuenta no está en Draft/Connected/Error.
    /// </summary>
    [HttpPost("accounts/{id:guid}/reauth")]
    [Authorize]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("connectors.g.accounts_manage")]
    public async Task<IActionResult> Reauth(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var ownership = await bus.InvokeAsync<Result<AccountOwnership>>(
            new ResolveAccountOwnershipQuery(tenantId, id),
            ct
        );
        if (ownership.IsFailure)
            return StatusCode(ownership.Error.ToHttpStatusCode(), ownership.Error);
        if (!await CanManageAsync(ownership.Value, userId, requireModule: true, ct))
            return Forbid();

        var result = await bus.InvokeAsync<Result>(new SetupWatchCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
