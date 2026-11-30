using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.SetAddOnPrices;
using TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Domain.Pricing;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>Autoría del catálogo de add-ons — solo PlatformAdmin.</summary>
[ApiController]
[Route("admin/subscription/addons")]
[Authorize]
[HasPermission(SubscriptionPermissions.CatalogManage)]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AddOnsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>CAT-F3.5 — Crea y publica un add-on de cuota genérico (<c>storage</c>, <c>+invitaciones</c>,
    /// etc.) con un entitlement aditivo (MergeStrategy = Sum/Max) sobre una entitlement key existente, y
    /// un opcional <c>MutexGroup</c> para exclusividad entre SKUs del mismo grupo. El pipeline runtime
    /// (snapshot + evento + consumers) ya respeta MergeStrategy sin cambios adicionales.</summary>
    [HttpPost("quota")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<Guid>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateQuota([FromBody] CreateQuotaAddOnRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<Guid>>(
            new CreateQuotaAddOnCommand(
                request.Code,
                request.Name,
                request.Description,
                request.EntitlementKey,
                request.ValueType,
                request.EntitlementAmount,
                request.MergeStrategy,
                request.MutexGroup,
                request.MonthlyUsd,
                request.YearlyUsd,
                userId
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>F11: todos los add-ons (borradores, publicados y retirados) con estado, precio y lo que conceden.</summary>
    [HttpGet]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<AddOnDefinitionAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<AddOnDefinitionAdminResponse>>>(
            new ListAddOnDefinitionsQuery(),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>F8: alta de un add-on que enciende una feature del registro (regla Or). Nace en borrador.</summary>
    [HttpPost("feature")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<Guid>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateFeature([FromBody] CreateFeatureAddOnRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<Guid>>(
            new CreateFeatureAddOnCommand(
                request.Code,
                request.EntitlementKey,
                request.Labels.EnName ?? string.Empty,
                request.Labels.EnDescription ?? string.Empty,
                request.Labels.EsName ?? string.Empty,
                request.Labels.EsDescription ?? string.Empty,
                request.MonthlyUsd,
                request.YearlyUsd,
                request.MutexGroup,
                userId
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Corrección del dueño (2026-11-30): pone a la venta un add-on en borrador, sin desplegar. Exige motivo.</summary>
    [HttpPost("{addOnId:guid}/publish")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Publish(Guid addOnId, [FromBody] AddOnReasonRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new PublishAddOnCommand(addOnId, request.Reason, userId), ct);
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Oficinas y unidades que tienen el add-on antes de retirarlo. No cambia nada.</summary>
    [HttpPost("{addOnId:guid}/withdraw/preview")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<AddOnWithdrawalPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewWithdraw(Guid addOnId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<AddOnWithdrawalPreview>>(
            new PreviewAddOnWithdrawalQuery(addOnId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Deja de vender el add-on. Lo comprado sigue y se renueva; no se corta nada. Exige motivo.</summary>
    [HttpPost("{addOnId:guid}/withdraw")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Withdraw(Guid addOnId, [FromBody] AddOnReasonRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new WithdrawAddOnCommand(addOnId, request.Reason, userId), ct);
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>F10 (COM-017): nombre y descripción en/es que muestran el landing y el CRM.</summary>
    [HttpPut("{addOnId:guid}/labels")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetLabels(
        Guid addOnId,
        [FromBody] CatalogLabelsRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetCatalogLabelsCommand(
                CatalogLabelTarget.AddOn,
                addOnId.ToString(),
                request.EnName,
                request.EnDescription,
                request.EsName,
                request.EsDescription,
                userId
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Precio nuevo de un add-on: edición nueva (las altas la pagan ya; las vigentes solo con una migración de
    /// precio). Exige <c>reason</c>; el mismo precio no crea edición.</summary>
    [HttpPut("{addOnId:guid}/prices")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPrices(
        Guid addOnId,
        [FromBody] SetAddOnPricesRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetAddOnPricesCommand(addOnId, request.MonthlyUsd, request.YearlyUsd, userId, request.Reason),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>PRICE-GAP-12: oficinas por edición y lo que pagan hoy y pagarían con este precio. No cambia nada.</summary>
    [HttpPost("{addOnId:guid}/prices/preview")]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceImpactPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewPrices(
        Guid addOnId,
        [FromBody] PriceImpactRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PriceImpactPreview>>(
            new PreviewPriceImpactQuery(
                PriceConceptKind.AddOn,
                addOnId.ToString(),
                request.MonthlyUsd,
                request.YearlyUsd
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }
}

public sealed record AddOnReasonRequest(string? Reason);

public sealed record CreateFeatureAddOnRequest(
    string Code,
    string EntitlementKey,
    CatalogLabelsRequest Labels,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    string? MutexGroup
);

public sealed record SetAddOnPricesRequest(decimal MonthlyUsd, decimal YearlyUsd, string? Reason = null);

public sealed record CreateQuotaAddOnRequest(
    string Code,
    string Name,
    string Description,
    string EntitlementKey,
    string ValueType,
    string EntitlementAmount,
    string MergeStrategy,
    string? MutexGroup,
    decimal MonthlyUsd,
    decimal YearlyUsd
);
