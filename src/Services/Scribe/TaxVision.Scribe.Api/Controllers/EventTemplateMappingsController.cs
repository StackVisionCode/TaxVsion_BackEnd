using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.EventMappings.Commands;
using TaxVision.Scribe.Application.EventMappings.Queries;
using TaxVision.Scribe.Domain;
using Wolverine;

namespace TaxVision.Scribe.Api.Controllers;

/// <summary>
/// Reglas de resolución evento→template (ej. "auth.password_reset_requested.v1" → "auth.password_reset").
/// EventKey/Scope/TenantId/Locale son la identidad de la regla; editar solo cambia a qué TemplateKey
/// apunta, su prioridad o si está habilitada — no la identidad (borrar y recrear para eso).
/// RBAC Fase 10: <c>User.IsPlatformAdmin()</c> se pasa como dato al command/query para resolución de
/// scope System vs Tenant (no es un atajo de autorización) — ver nota en EmailTemplatesController.
/// </summary>
[ApiController]
[Route("scribe/event-mappings")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class EventTemplateMappingsController(IMessageBus bus) : ControllerBase
{
    public sealed record CreateEventTemplateMappingRequest(
        TemplateScope Scope,
        string EventKey,
        string TemplateKey,
        string? Locale,
        int Priority = 0
    );

    public sealed record UpdateEventTemplateMappingRequest(string TemplateKey, int Priority, bool Enabled);

    [HttpPost]
    [HasPermission(ScribePermissions.EventMappingsWrite)]
    [RateLimit("scribe.g.event_mapping_manage")]
    [ProducesResponseType<EventTemplateMappingResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateEventTemplateMappingRequest request, CancellationToken ct)
    {
        User.TryGetTenantId(out var tenantId);
        var command = new CreateEventTemplateMappingCommand(
            request.Scope,
            request.Scope == TemplateScope.Tenant ? tenantId : null,
            User.IsPlatformAdmin(),
            request.EventKey,
            request.TemplateKey,
            request.Locale,
            request.Priority,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<EventTemplateMappingResponse>>(command, ct);
        return result.IsSuccess
            ? Created($"/scribe/event-mappings/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [HasPermission(ScribePermissions.EventMappingsRead)]
    [RateLimit("scribe.f.event_mapping_read")]
    [ProducesResponseType<IReadOnlyList<EventTemplateMappingResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result<IReadOnlyList<EventTemplateMappingResponse>>>(
            new GetEventTemplateMappingsQuery(tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(ScribePermissions.EventMappingsRead)]
    [RateLimit("scribe.f.event_mapping_read")]
    [ProducesResponseType<EventTemplateMappingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result<EventTemplateMappingResponse>>(
            new GetEventTemplateMappingByIdQuery(id, tenantId, User.IsPlatformAdmin()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(ScribePermissions.EventMappingsWrite)]
    [RateLimit("scribe.g.event_mapping_manage")]
    [ProducesResponseType<EventTemplateMappingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateEventTemplateMappingRequest request,
        CancellationToken ct
    )
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var command = new UpdateEventTemplateMappingCommand(
            id,
            tenantId,
            User.IsPlatformAdmin(),
            request.TemplateKey,
            request.Priority,
            request.Enabled,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<EventTemplateMappingResponse>>(command, ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(ScribePermissions.EventMappingsWrite)]
    [RateLimit("scribe.g.event_mapping_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result>(
            new DeleteEventTemplateMappingCommand(
                id,
                tenantId,
                User.IsPlatformAdmin(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
