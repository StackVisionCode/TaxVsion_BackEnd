using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Customer.Api.Requests;
using TaxVision.Customer.Application.Privacy;
using Wolverine;

namespace TaxVision.Customer.Api.Controllers;

/// <summary>
/// PB-07 (D-13): bandeja de solicitudes de privacidad de los clientes (acceso, borrado y corrección). Solo el
/// administrador de la oficina; el operador de plataforma no la ve.
/// </summary>
[ApiController]
[Route("customers/privacy-requests")]
[Authorize]
[HasPermission(CustomersPermissions.Manage)]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class PrivacyRequestsController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("customer.f.list")]
    [ProducesResponseType<IReadOnlyList<PrivacyRequestResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] bool includeClosed = false, CancellationToken ct = default)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        return Ok(
            await bus.InvokeAsync<IReadOnlyList<PrivacyRequestResponse>>(
                new ListPrivacyRequestsQuery(tenantId, includeClosed),
                ct
            )
        );
    }

    [HttpPost]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<PrivacyRequestResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Receive([FromBody] ReceivePrivacyRequestRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PrivacyRequestResponse>>(
            new ReceivePrivacyRequestCommand(
                tenantId,
                userId,
                body.Kind,
                body.CustomerId,
                body.ReceivedOn,
                body.Details
            ),
            ct
        );
        if (result.IsSuccess)
            return Created($"/customers/privacy-requests/{result.Value.Id}", result.Value);
        if (result.Error.Code == "Customer.NotFound")
            return NotFound(result.Error);
        return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/status")]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<PrivacyRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeStatus(
        Guid id,
        [FromBody] ChangePrivacyRequestStatusRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PrivacyRequestResponse>>(
            new ChangePrivacyRequestStatusCommand(tenantId, userId, id, body.Status, body.Response),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Plazo de respuesta vigente, para mostrarlo al dar de alta.
    [HttpGet("settings")]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<PrivacySettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSettings(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<PrivacySettingsResponse>(new GetPrivacySettingsQuery(), ct));
}

/// <summary>
/// PB-14 (D-95): clientes archivados sin actividad (enlace del aviso mensual). Solo lista; borrar es "Delete client".
/// </summary>
[ApiController]
[Route("customers/archived-review")]
[Authorize]
[HasPermission(CustomersPermissions.Manage)]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class ArchivedClientReviewController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("customer.f.list")]
    [ProducesResponseType<StaleArchivedClientsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        return Ok(await bus.InvokeAsync<StaleArchivedClientsResponse>(new ListStaleArchivedClientsQuery(tenantId), ct));
    }
}

/// <summary>PB-07: reglas de privacidad de la plataforma, editables en la consola.</summary>
[ApiController]
[Route("customers/admin/privacy-settings")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PrivacySettingsAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("customer.f.get")]
    [ProducesResponseType<PrivacySettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<PrivacySettingsResponse>(new GetPrivacySettingsQuery(), ct));

    [HttpPut]
    [HasPermission(PlatformPermissions.TenantsRetentionManage)]
    [RateLimit("customer.g.write")]
    [ProducesResponseType<PrivacySettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update([FromBody] UpdatePrivacySettingsRequest body, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PrivacySettingsResponse>>(
            new UpdatePrivacySettingsCommand(
                body.RequestDeadlineDays,
                body.ReturnRetentionYears,
                HttpContext.GetPlatformOperatorStamp(),
                body.ArchivedClientReviewYears
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
