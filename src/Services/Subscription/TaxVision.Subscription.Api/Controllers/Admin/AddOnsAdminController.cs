using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.ReturnAddOnToSale;
using TaxVision.Subscription.Application.AddOns.Commands.SetAddOnPrices;
using TaxVision.Subscription.Application.AddOns.Commands.UpdateAddOnDraft;
using TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Pricing;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>Autoría del catálogo de add-ons — solo PlatformAdmin.</summary>
[ApiController]
[Route("admin/subscription/addons")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AddOnsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>
    /// CAT-F3.5 / Inv. 08 F2 — alta en BORRADOR de un add-on de cuota sobre cualquier clave vendible del registro
    /// (tipo y regla del registro; si no vienen, se toman de ahí), con compra múltiple, tope por compra, requisitos,
    /// grupo visible, orden y textos en/es opcionales. Se vende al publicarlo (<c>POST {id}/publish</c>).
    /// </summary>
    [HttpPost("quota")]
    [HasPermission(PlatformPermissions.CatalogManage)]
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
                userId,
                request.AllowMultipleInstances,
                request.MaxQuantityPerPurchase,
                request.Prerequisites?.AllOf,
                request.Prerequisites?.AnyOf,
                request.DisplayCategory,
                request.SortOrder,
                request.EsName,
                request.EsDescription,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>
    /// Inv. 08 F2 — ajusta un add-on en borrador: cuánto concede, compra múltiple, tope por compra, grupo excluyente,
    /// requisitos, grupo visible y orden. Reemplaza todo. Uno publicado no se edita (D3): se crea otro y se retira.
    /// </summary>
    [HttpPut("{addOnId:guid}/draft")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateDraft(
        Guid addOnId,
        [FromBody] UpdateAddOnDraftRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdateAddOnDraftCommand(
                addOnId,
                request.AllowMultipleInstances,
                request.MaxQuantityPerPurchase,
                request.MutexGroup,
                request.Prerequisites?.AllOf,
                request.Prerequisites?.AnyOf,
                request.DisplayCategory,
                request.SortOrder,
                request.GrantKey,
                request.GrantAmount,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Inv. 08 F3 — modo de cada cupo vendible tal como lo publicó su servicio (sin fila = no confirmado).</summary>
    [HttpGet("quota-modes")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<QuotaEnforcementModeResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> QuotaModes(CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<QuotaEnforcementModeResponse>>(new ListQuotaEnforcementModesQuery(), ct)
        );

    /// <summary>F11: todos los add-ons (borradores, publicados y retirados) con estado, precio y lo que conceden.</summary>
    [HttpGet]
    [HasPermission(PlatformPermissions.CatalogRead)]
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
    [HasPermission(PlatformPermissions.CatalogManage)]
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
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Corrección del dueño (2026-11-30): pone a la venta un add-on en borrador, sin desplegar. Exige motivo.</summary>
    [HttpPost("{addOnId:guid}/publish")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Publish(Guid addOnId, [FromBody] AddOnReasonRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new PublishAddOnCommand(addOnId, request.Reason, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Oficinas y unidades que tienen el add-on antes de retirarlo. No cambia nada.</summary>
    [HttpPost("{addOnId:guid}/withdraw/preview")]
    [HasPermission(PlatformPermissions.CatalogManage)]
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
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Withdraw(Guid addOnId, [FromBody] AddOnReasonRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new WithdrawAddOnCommand(addOnId, request.Reason, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Vuelve a vender un add-on retirado, con el precio que tenía. Exige motivo.</summary>
    [HttpPost("{addOnId:guid}/return-to-sale")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ReturnToSale(
        Guid addOnId,
        [FromBody] AddOnReasonRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReturnAddOnToSaleCommand(
                addOnId,
                request.Reason,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>F10 (COM-017): nombre y descripción en/es que muestran el landing y el CRM.</summary>
    [HttpPut("{addOnId:guid}/labels")]
    [HasPermission(PlatformPermissions.CatalogManage)]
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
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Precio nuevo de un add-on: edición nueva (las altas la pagan ya; las vigentes solo con una migración de
    /// precio). Exige <c>reason</c>; el mismo precio no crea edición.</summary>
    [HttpPut("{addOnId:guid}/prices")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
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
            new SetAddOnPricesCommand(
                addOnId,
                request.MonthlyUsd,
                request.YearlyUsd,
                userId,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>PRICE-GAP-12: oficinas por edición y lo que pagan hoy y pagarían con este precio. No cambia nada.</summary>
    [HttpPost("{addOnId:guid}/prices/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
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
    string? ValueType,
    string EntitlementAmount,
    string? MergeStrategy,
    string? MutexGroup,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    bool AllowMultipleInstances = false,
    int? MaxQuantityPerPurchase = null,
    AddOnPrerequisitesRequest? Prerequisites = null,
    string? DisplayCategory = null,
    int SortOrder = 0,
    string? EsName = null,
    string? EsDescription = null
);

/// <summary>Requisitos: todas las de <c>AllOf</c> y, si hay, al menos una de <c>AnyOf</c>.</summary>
public sealed record AddOnPrerequisitesRequest(IReadOnlyList<string>? AllOf, IReadOnlyList<string>? AnyOf);

public sealed record UpdateAddOnDraftRequest(
    bool AllowMultipleInstances,
    int? MaxQuantityPerPurchase,
    string? MutexGroup,
    AddOnPrerequisitesRequest? Prerequisites,
    string? DisplayCategory,
    int SortOrder,
    string? GrantKey = null,
    string? GrantAmount = null
);
