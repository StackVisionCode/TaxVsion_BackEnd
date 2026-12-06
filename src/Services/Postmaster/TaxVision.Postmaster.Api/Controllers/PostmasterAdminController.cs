using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Postmaster.Api.Authorization;
using TaxVision.Postmaster.Api.Idempotency;
using TaxVision.Postmaster.Application.Operations;
using TaxVision.Postmaster.Domain.Suppression;
using Wolverine;

namespace TaxVision.Postmaster.Api.Controllers;

/// <summary>
/// V2-F8-L06: operación del correo para la consola de plataforma. Solo metadatos: conteos, destinatarios enmascarados
/// y el proveedor del sistema sin secretos. Quitar una supresión por rebote (por su id) es una reparación con motivo,
/// reautenticación y auditoría del operador; una queja de spam nunca se levanta.
/// </summary>
[ApiController]
// Bajo /postmaster: el Gateway solo enruta ese prefijo.
[Route("postmaster/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PostmasterAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Motivo del operador (10–500).</summary>
    public sealed record LiftBounceSuppressionRequest(string? Reason);

    /// <summary>Rebotes, quejas, supresiones y «sin confirmar», globales y por oficina.</summary>
    [HttpGet("delivery-health")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("postmaster.f.suppression_list")]
    [ProducesResponseType<DeliveryHealthOverview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDeliveryHealth(
        [FromQuery] int sinceDays = 30,
        [FromQuery] int top = 50,
        CancellationToken ct = default
    ) => Ok(await bus.InvokeAsync<DeliveryHealthOverview>(new GetDeliveryHealthQuery(sinceDays, top), ct));

    /// <summary>Rebotes y quejas recientes de una oficina, con el destinatario enmascarado.</summary>
    [HttpGet("tenants/{tenantId:guid}/bounces")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("postmaster.f.suppression_list")]
    [ProducesResponseType<TenantBounceSummary>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTenantBounces(
        Guid tenantId,
        [FromQuery] int sinceDays = 30,
        [FromQuery] int take = 50,
        CancellationToken ct = default
    ) => Ok(await bus.InvokeAsync<TenantBounceSummary>(new GetTenantBounceSummaryQuery(tenantId, sinceDays, take), ct));

    /// <summary>Supresiones vigentes de una oficina, enmascaradas.</summary>
    [HttpGet("tenants/{tenantId:guid}/suppressions")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("postmaster.f.suppression_list")]
    [ProducesResponseType<IReadOnlyList<SuppressionEntrySummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTenantSuppressions(
        Guid tenantId,
        [FromQuery] SuppressionReason? reason,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default
    ) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<SuppressionEntrySummary>>(
                new ListTenantSuppressionsQuery(tenantId, reason, page, pageSize),
                ct
            )
        );

    /// <summary>
    /// Quita una supresión por rebote de la oficina, elegida por el id de la lista. 409
    /// <c>SuppressionListEntry.ComplaintNeverLifted</c> si es una queja de spam; 409 <c>SuppressionListEntry.NotABounce</c>
    /// si es manual o por abuso; 404 si no es de esa oficina. Respeta <c>Idempotency-Key</c> si viene.
    /// </summary>
    [HttpPost("tenants/{tenantId:guid}/suppressions/{suppressionId:guid}/lift-bounce")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("postmaster.g.suppression_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> LiftBounceSuppression(
        Guid tenantId,
        Guid suppressionId,
        [FromBody] LiftBounceSuppressionRequest body,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result>(
            new LiftBounceSuppressionCommand(
                tenantId,
                suppressionId,
                body.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(PostmasterHttpErrors.StatusOf(result.Error), result.Error);
    }

    /// <summary>
    /// Proveedores de correo del sistema (NEW-PMS-01), sin contraseña ni usuario SMTP. Basta con leer la configuración o
    /// con administrar el proveedor.
    /// </summary>
    [HttpGet("system/providers")]
    [OperatorHasPermission(PlatformPermissions.ConfigRead, PlatformPermissions.EmailProvidersManage)]
    [RateLimit("postmaster.f.providers_read")]
    [ProducesResponseType<IReadOnlyList<SystemEmailProviderView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSystemProviders(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<SystemEmailProviderView>>(new ListSystemEmailProvidersQuery(), ct));

    /// <summary>Un proveedor para editarlo: si hay contraseña guardada y el usuario enmascarado, nunca el secreto.</summary>
    [HttpGet("system/providers/{providerCode}")]
    [OperatorHasPermission(PlatformPermissions.ConfigRead, PlatformPermissions.EmailProvidersManage)]
    [RateLimit("postmaster.f.providers_read")]
    [ProducesResponseType<SystemEmailProviderDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSystemProvider(string providerCode, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<SystemEmailProviderDetail>>(
            new GetSystemEmailProviderQuery(providerCode),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
