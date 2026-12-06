using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Commands.SetDispatchScope;
using TaxVision.Scribe.Application.Templates.Queries;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using Wolverine;

namespace TaxVision.Scribe.Api.Controllers;

/// <summary>
/// CRUD de EmailTemplate/EmailTemplateVersion + preview/validate (Fase 5).
/// RBAC Fase 10: los <c>User.IsPlatformAdmin()</c> de este archivo NO son el atajo que la Fase 10
/// audita — se pasan como dato al command/query para que el handler de Application decida si el
/// actor puede operar sobre <c>TemplateScope.System</c> (ver <c>CreateEmailTemplateHandler</c> y
/// símiles: <c>if (scope == System &amp;&amp; !isPlatformAdmin) return Forbid</c>). Se mantienen.
/// </summary>
[ApiController]
[Route("scribe/templates")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class EmailTemplatesController(IMessageBus bus) : ControllerBase
{
    public sealed record CreateEmailTemplateRequest(
        TemplateScope Scope,
        string TemplateKey,
        string Name,
        string? Description,
        TemplateChannel Channel = TemplateChannel.Email
    );

    public sealed record AddDraftVersionRequest(
        string Subject,
        string? HtmlContent,
        string? TextContent,
        string? DesignJson,
        Guid? LayoutId,
        int? LayoutVersionNumber,
        IReadOnlyList<VariableDefinitionInput> VariableDefinitions
    );

    public sealed record PreviewRequest(IReadOnlyDictionary<string, object?> SampleVariables);

    /// <summary><c>scope</c> null suelta el override y devuelve la decision al layout.</summary>
    public sealed record SetDispatchScopeRequest(string? Scope);

    /// <summary>
    /// Fija a mano desde que buzon sale esta plantilla. PlatformAdmin-only (el atributo a nivel de
    /// accion acota el del controlador): el carril vale para todas las oficinas, no para una.
    ///
    /// <para>Solo puede restringir la política de la clave: <c>TenantPreferred</c> sobre una clave que no es
    /// <c>OfficePreferred</c> responde 409 <c>EmailTemplate.DispatchScopeNotAllowed</c>.</para>
    /// </summary>
    [HttpPut("{templateKey}/dispatch-scope")]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [HasPermission(PlatformPermissions.TemplatesManage)]
    [RateLimit("scribe.g.template_manage")]
    [ProducesResponseType<SetTemplateDispatchScopeResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetDispatchScope(
        string templateKey,
        [FromBody] SetDispatchScopeRequest request,
        CancellationToken ct
    )
    {
        User.TryGetUserId(out var userId);

        var result = await bus.InvokeAsync<Result<SetTemplateDispatchScopeResult>>(
            new SetTemplateDispatchScopeCommand(
                templateKey,
                request.Scope,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        // El ajuste relajaría la política de la clave: conflicto con su clasificación (03 §6.6).
        return result.Error.Code == "EmailTemplate.DispatchScopeNotAllowed"
            ? Conflict(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost]
    [HasPermission(ScribePermissions.TemplatesWrite)]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.TemplatesManage)]
    [RateLimit("scribe.g.template_manage")]
    [ProducesResponseType<EmailTemplateResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateEmailTemplateRequest request, CancellationToken ct)
    {
        User.TryGetUserId(out var userId);
        User.TryGetTenantId(out var tenantId);
        var command = new CreateEmailTemplateCommand(
            request.Scope,
            request.Scope == TemplateScope.Tenant ? tenantId : null,
            User.IsPlatformAdmin(),
            request.TemplateKey,
            request.Name,
            request.Description,
            userId,
            request.Channel,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<EmailTemplateResponse>>(command, ct);
        return result.IsSuccess
            ? Created($"/scribe/templates/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/versions")]
    [HasPermission(ScribePermissions.TemplatesWrite)]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.TemplatesManage)]
    [RateLimit("scribe.g.template_manage")]
    [ProducesResponseType<EmailTemplateVersionResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> AddDraftVersion(
        Guid id,
        [FromBody] AddDraftVersionRequest request,
        CancellationToken ct
    )
    {
        User.TryGetUserId(out var userId);
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var command = new AddEmailTemplateDraftVersionCommand(
            id,
            tenantId,
            User.IsPlatformAdmin(),
            request.Subject,
            request.HtmlContent,
            request.TextContent,
            request.DesignJson,
            request.LayoutId,
            request.LayoutVersionNumber,
            request.VariableDefinitions,
            userId,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<EmailTemplateVersionResponse>>(command, ct);
        return result.IsSuccess
            ? Created($"/scribe/templates/{id}/versions/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/versions/{versionId:guid}/publish")]
    [HasPermission(ScribePermissions.TemplatesWrite)]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.TemplatesManage)]
    [RateLimit("scribe.g.template_manage")]
    [ProducesResponseType<EmailTemplateVersionResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PublishVersion(Guid id, Guid versionId, CancellationToken ct)
    {
        User.TryGetUserId(out var userId);
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var command = new PublishEmailTemplateVersionCommand(
            id,
            versionId,
            tenantId,
            User.IsPlatformAdmin(),
            userId,
            HttpContext.GetPlatformOperatorStamp()
        );
        var result = await bus.InvokeAsync<Result<EmailTemplateVersionResponse>>(command, ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>SCR-PD: historial de versiones; <c>managedByCode</c> = la siembra el código (sin restaurar ni publicar).</summary>
    [HttpGet("{id:guid}/versions")]
    [HasPermission(ScribePermissions.TemplatesRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<EmailTemplateVersionHistory>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Versions(Guid id, CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result<EmailTemplateVersionHistory>>(
            new GetEmailTemplateVersionsQuery(id, tenantId, User.IsPlatformAdmin()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>SCR-PD: restaura una versión archivada como borrador nuevo (nunca reactiva la vieja).</summary>
    [HttpPost("{id:guid}/versions/{versionId:guid}/restore")]
    [HasPermission(ScribePermissions.TemplatesWrite)]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.TemplatesManage)]
    [RateLimit("scribe.g.template_manage")]
    [ProducesResponseType<EmailTemplateVersionResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Restore(Guid id, Guid versionId, CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result<EmailTemplateVersionResponse>>(
            new RestoreEmailTemplateVersionCommand(
                id,
                versionId,
                tenantId,
                User.IsPlatformAdmin(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsSuccess)
            return StatusCode(StatusCodes.Status201Created, result.Value);
        return result.Error.Code is "EmailTemplate.ManagedByCode" or "EmailTemplateVersion.NotArchived"
            ? Conflict(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/versions/{versionId:guid}/preview")]
    [HasPermission(ScribePermissions.TemplatesRead)]
    [RateLimit("scribe.j.template_preview")]
    [ProducesResponseType<PreviewTemplateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(
        Guid id,
        Guid versionId,
        [FromBody] PreviewRequest request,
        CancellationToken ct
    )
    {
        Guid? tenantId = User.TryGetTenantId(out var t1) ? t1 : null;
        var result = await bus.InvokeAsync<Result<PreviewTemplateResponse>>(
            new PreviewTemplateVersionQuery(versionId, request.SampleVariables, tenantId, User.IsPlatformAdmin()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/versions/{versionId:guid}/validate")]
    [HasPermission(ScribePermissions.TemplatesRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<TemplateValidationOutcome>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Validate(Guid id, Guid versionId, CancellationToken ct)
    {
        Guid? tenantId = User.TryGetTenantId(out var t) ? t : null;
        var result = await bus.InvokeAsync<Result<TemplateValidationOutcome>>(
            new ValidateTemplateVersionQuery(versionId, tenantId, User.IsPlatformAdmin()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
