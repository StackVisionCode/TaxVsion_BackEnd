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
using TaxVision.Subscription.Application.Catalog.Commands.CreateModule;
using TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;
using TaxVision.Subscription.Application.Catalog.Commands.UpdateModule;
using TaxVision.Subscription.Application.Catalog.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

[ApiController]
[Route("admin/subscription/modules")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ModulesAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(IReadOnlyList<ModuleAdminResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<ModuleAdminResponse>>>(
            new GetModulesForAdminQuery(),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("{code}")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(string code, [FromBody] UpdateModuleRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdateModuleCommand(
                code,
                request.Category,
                request.AddonPriceMonthlyUsd,
                request.AddonPriceYearlyUsd,
                userId,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>F10 (COM-017): nombre y descripción en/es que muestran el landing y el CRM.</summary>
    [HttpPut("{code}/labels")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetLabels(
        string code,
        [FromBody] CatalogLabelsRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetCatalogLabelsCommand(
                CatalogLabelTarget.Module,
                code,
                request.EnName,
                request.EnDescription,
                request.EsName,
                request.EsDescription,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateModuleRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<Guid>>(
            new CreateModuleCommand(
                request.Code,
                request.Name,
                request.Description,
                request.Category,
                request.AddonPriceMonthlyUsd,
                request.AddonPriceYearlyUsd,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Created($"/admin/subscription/modules/{request.Code.Trim().ToLowerInvariant()}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}

/// <summary><c>Reason</c> es obligatorio si cambia el precio de un módulo que ya se vende como add-on.</summary>
public sealed record UpdateModuleRequest(
    string Category,
    decimal? AddonPriceMonthlyUsd,
    decimal? AddonPriceYearlyUsd,
    string? Reason = null
);

public sealed record CreateModuleRequest(
    string Code,
    string Name,
    string Description,
    string Category,
    decimal? AddonPriceMonthlyUsd,
    decimal? AddonPriceYearlyUsd
);
