using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Platform.Commands;
using TaxVision.Tenant.Application.Platform.Queries;
using TaxVision.Tenant.Domain.Platform;
using Wolverine;

namespace TaxVision.Tenant.Api.Controllers;

/// <summary>
/// Marca y dominio de la PLATAFORMA (nombre comercial, razón social, dominio base, host de la API,
/// correos de contacto). Solo el PlatformAdmin: marca y correos con <c>platform.branding.manage</c>; dominio y host
/// de la API con <c>platform.settings.domain.manage</c> y reautenticación. Cada cambio se publica a todos los servicios.
///
/// <para>Cambiar el dominio acá NO mueve DNS, certificados ni las URLs registradas en Google, Microsoft,
/// Stripe o el proveedor de correo: eso tiene que estar listo antes, o los links salen a un host
/// que no responde.</para>
/// </summary>
[ApiController]
[Route("platform/settings")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformSettingsController(IMessageBus bus, ILogger<PlatformSettingsController> logger)
    : ControllerBase
{
    [HttpGet]
    [HasPermission(TenantBrandingPermissions.Platform)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<PlatformSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformSettingsResponse>>(new GetPlatformSettingsQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut]
    [HasPermission(TenantBrandingPermissions.Platform)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<PlatformSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Update([FromBody] UpdatePlatformSettingsRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Forbid();

        // Sin "contact" en el cuerpo se conserva el vigente.
        var contact = request.Contact is { } c
            ? PlatformContact.Create(
                c.ContactEmail,
                c.Phone,
                c.Address?.Line1,
                c.Address?.Line2,
                c.Address?.City,
                c.Address?.State,
                c.Address?.PostalCode,
                c.Address?.Country
            )
            : null;
        if (contact is { IsFailure: true })
            return BadRequest(contact.Error);

        // D-77: sin "dmcaAgent" en el cuerpo se conserva el vigente.
        var dmcaAgent = request.DmcaAgent is { } d
            ? PlatformDmcaAgent.Create(d.Name, d.Address, d.Email, d.Phone)
            : null;
        if (dmcaAgent is { IsFailure: true })
            return BadRequest(dmcaAgent.Error);

        var result = await bus.InvokeAsync<Result<PlatformSettingsResponse>>(
            new UpdatePlatformSettingsCommand(
                actorId,
                request.BrandName,
                request.LegalName,
                request.BaseDomain,
                request.ApiHost,
                request.SupportEmail,
                request.BillingEmail,
                HttpContext.GetPlatformOperatorStamp()
            )
            {
                // V2-F8-L13: el dominio y el host de la API van por PUT platform/settings/domain.
                DomainChangeAllowed = false,
                Contact = contact?.Value,
                DmcaAgent = dmcaAgent?.Value,
                TaxId = request.TaxId,
            },
            ct
        );
        if (result.IsFailure)
            return result.Error.Code == "PlatformSettings.DomainChangeRequiresDedicatedEndpoint"
                ? Conflict(result.Error)
                : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        // Config global de la plataforma: queda en el log quién la cambió y a qué versión.
        logger.LogWarning(
            "Platform settings changed to v{Version} (brand={BrandName}, domain={BaseDomain}, api={ApiHost}) "
                + "by platformAdmin={ActorId}",
            result.Value.Version,
            result.Value.BrandName,
            result.Value.BaseDomain,
            result.Value.ApiHost,
            actorId
        );
        return Ok(result.Value);
    }

    /// <summary>Dominio vigente para quien lo cambia: el mismo permiso que el cambio, sin marca ni correos.</summary>
    [HttpGet("domain")]
    [HasPermission(PlatformPermissions.SettingsDomainManage)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<PlatformDomainSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetDomain(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformSettingsResponse>>(new GetPlatformSettingsQuery(), ct);
        return result.IsSuccess
            ? Ok(PlatformDomainSettingsResponse.From(result.Value))
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// V2-F8-L13: dominio base y host de la API, con permiso propio, reautenticación reciente y motivo. La marca y
    /// los correos no cambian.
    /// </summary>
    [HttpPut("domain")]
    [HasPermission(PlatformPermissions.SettingsDomainManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<PlatformSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ChangeDomain([FromBody] ChangePlatformDomainRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<PlatformSettingsResponse>>(
            new ChangePlatformDomainCommand(
                actorId,
                request.BaseDomain,
                request.ApiHost,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsFailure)
            return
                result.Error.Code
                    is "Platform.ReasonInvalid"
                        or "PlatformSettings.BaseDomain"
                        or "PlatformSettings.ApiHost"
                ? BadRequest(result.Error)
                : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        logger.LogWarning(
            "Platform domain changed to v{Version} (domain={BaseDomain}, api={ApiHost}) by platformAdmin={ActorId}",
            result.Value.Version,
            result.Value.BaseDomain,
            result.Value.ApiHost,
            actorId
        );
        return Ok(result.Value);
    }
}

public sealed record ChangePlatformDomainRequest(string BaseDomain, string ApiHost, string? Reason);

public sealed record UpdatePlatformSettingsRequest(
    string BrandName,
    string LegalName,
    string BaseDomain,
    string ApiHost,
    string SupportEmail,
    string BillingEmail,
    PlatformContactRequest? Contact = null,
    PlatformDmcaAgentRequest? DmcaAgent = null,
    // PW-27: EIN de la plataforma; null conserva, vacío borra.
    string? TaxId = null
);

public sealed record PlatformDmcaAgentRequest(string? Name, string? Address, string? Email, string? Phone);

public sealed record PlatformContactRequest(string? ContactEmail, string? Phone, PlatformAddressRequest? Address);

public sealed record PlatformAddressRequest(
    string? Line1,
    string? Line2,
    string? City,
    string? State,
    string? PostalCode,
    string? Country
);
