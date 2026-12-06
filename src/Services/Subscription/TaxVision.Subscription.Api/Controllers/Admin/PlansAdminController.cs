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
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Plans.Commands.CreateDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.CreatePlan;
using TaxVision.Subscription.Application.Plans.Commands.DeprecatePlan;
using TaxVision.Subscription.Application.Plans.Commands.PlanSales;
using TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.ReplaceDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.SetPlanModules;
using TaxVision.Subscription.Application.Plans.Commands.SetPlanPrices;
using TaxVision.Subscription.Application.Plans.Commands.UpdatePlanMetadata;
using TaxVision.Subscription.Application.Plans.Queries;
using TaxVision.Subscription.Domain.Pricing;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>Autoría de planes — solo PlatformAdmin.</summary>
[ApiController]
[Route("admin/subscription/plans")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlansAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>CAT-F2.2 — lista completa de planes para la pantalla de autoría. Incluye TODAS las
    /// versiones (Draft/Published/Superseded/Archived) con features, entitlements y price tiers;
    /// el GET público <c>/subscription/plans</c> sólo expone la versión publicada.</summary>
    [HttpGet]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(IReadOnlyList<PlanAdminResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PlanAdminResponse>>>(new GetPlansForAdminQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CAT-F2.3 — crea un plan nuevo con versión v1 en Draft (sin módulos ni precios).
    /// El plan no sale en el listado público ni se puede contratar hasta que se publique su versión.</summary>
    [HttpPost]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(CreatePlanResult), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreatePlanRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CreatePlanResult>>(
            new CreatePlanCommand(
                request.Code,
                request.Name,
                request.Description,
                request.Tier,
                request.SupportedBillingCycles ?? [],
                request.TrialDaysDefault,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        return CreatedAtAction(nameof(List), null, result.Value);
    }

    /// <summary>CAT-F2.3 — edita Name/Description del plan. No cambia Code ni Tier ni versiones.</summary>
    [HttpPut("{planId:guid}")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateMetadata(
        Guid planId,
        [FromBody] UpdatePlanMetadataRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdatePlanMetadataCommand(
                planId,
                request.Name,
                request.Description,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fija los módulos (module.*) del plan: publica una edición nueva para quien contrate desde ahora.
    /// Las oficinas existentes conservan su edición (D4); para moverlas está la migración de suscriptores.</summary>
    [HttpPut("{planId:guid}/modules")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> SetModules(
        Guid planId,
        [FromBody] SetPlanModulesRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetPlanModulesCommand(
                planId,
                request.Modules ?? [],
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Accepted() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CAT-F2.4 — reemplaza el contenido completo de una versión Draft (módulos, features,
    /// entitlements, price tiers, trial, ciclos). Si la versión no es Draft devuelve 409: para cambiar
    /// una publicada hay que crear una versión nueva (<c>POST .../versions</c>, F2.5).</summary>
    [HttpPut("{planId:guid}/versions/{versionId:guid}/draft")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ReplaceDraft(
        Guid planId,
        Guid versionId,
        [FromBody] ReplaceDraftVersionRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReplaceDraftVersionCommand(
                planId,
                versionId,
                request.Modules ?? [],
                request.Features ?? [],
                request.Entitlements ?? [],
                request.PriceTiers ?? [],
                request.TrialDaysDefault,
                request.SupportedBillingCycles ?? [],
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CAT-F2.5 — abre una versión Draft nueva (v+1) para el plan. Solo una Draft a la vez.</summary>
    [HttpPost("{planId:guid}/versions")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(CreateDraftVersionResult), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateDraft(
        Guid planId,
        [FromBody] CreateDraftVersionRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CreateDraftVersionResult>>(
            new CreateDraftVersionCommand(
                planId,
                request.TrialDaysDefault,
                request.SupportedBillingCycles ?? [],
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(List), null, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>F10 (COM-017): nombre y descripción en/es que muestran el landing y el CRM.</summary>
    [HttpPut("{planId:guid}/labels")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetLabels(
        Guid planId,
        [FromBody] CatalogLabelsRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetCatalogLabelsCommand(
                CatalogLabelTarget.Plan,
                planId.ToString(),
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

    /// <summary>CAT-F2.5 — publica una versión Draft para quien contrate desde ahora y supersede la anterior.
    /// Las oficinas existentes conservan su edición (D4); el recálculo solo refleja cambios del catálogo de
    /// módulos. Para moverlas está la migración de suscriptores.</summary>
    [HttpPost("{planId:guid}/versions/{versionId:guid}/publish")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PublishVersion(
        Guid planId,
        Guid versionId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PublishVersionRequest? request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new PublishDraftVersionCommand(
                planId,
                versionId,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp(),
                PreviewToken: request?.PreviewToken
            ),
            ct
        );
        return result.IsSuccess ? Accepted()
            : result.Error.Code is "Plan.PublishPreviewStale" or "Plan.PublishPreviewExpired" ? Conflict(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>V2-F6-L06: vista previa de publicar: oficinas del plan, claves que cambian y oficinas por encima del
    /// nuevo cupo, con el token que exige la publicación. No cambia nada.</summary>
    [HttpPost("{planId:guid}/versions/{versionId:guid}/publish/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PublishVersionPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewPublishVersion(Guid planId, Guid versionId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PublishVersionPreview>>(
            new PreviewPublishVersionQuery(planId, versionId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>D13 — vista previa de deprecar (fin de vida, de una sola vía): oficinas, bloqueos y token. No cambia nada.</summary>
    [HttpPost("{planId:guid}/deprecate/preview")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PlanOperationPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> PreviewDeprecate(Guid planId, CancellationToken ct) =>
        PreviewAsync(planId, PlanOperation.Deprecate, ct);

    /// <summary>D13 — deprecar con el token de la vista previa y un motivo. También lo retira de la venta.</summary>
    [HttpPost("{planId:guid}/deprecate")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Deprecate(
        Guid planId,
        [FromBody] ConfirmPlanOperationRequest request,
        CancellationToken ct
    ) =>
        SendAsync(
            userId => new DeprecatePlanCommand(
                planId,
                userId,
                request.ConfirmationToken,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    /// <summary>D13 — vista previa de archivar: solo un plan deprecado y sin oficinas.</summary>
    [HttpPost("{planId:guid}/archive/preview")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PlanOperationPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> PreviewArchive(Guid planId, CancellationToken ct) =>
        PreviewAsync(planId, PlanOperation.Archive, ct);

    /// <summary>D13 — archivar con el token de la vista previa y un motivo.</summary>
    [HttpPost("{planId:guid}/archive")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Archive(
        Guid planId,
        [FromBody] ConfirmPlanOperationRequest request,
        CancellationToken ct
    ) =>
        SendAsync(
            userId => new ArchivePlanCommand(
                planId,
                userId,
                request.ConfirmationToken,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    /// <summary>Ofrece el plan en el listado público y en el alta.</summary>
    [HttpPost("{planId:guid}/on-sale")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> PutOnSale(Guid planId, CancellationToken ct) =>
        SendAsync(
            userId => new PutPlanOnSaleCommand(planId, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );

    /// <summary>D13 — vista previa de retirar de la venta: oficinas en el plan, bloqueos y token. No cambia nada.</summary>
    [HttpPost("{planId:guid}/off-sale/preview")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PlanOperationPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> PreviewWithdrawFromSale(Guid planId, CancellationToken ct) =>
        PreviewAsync(planId, PlanOperation.WithdrawFromSale, ct);

    /// <summary>D13 — retirar de la venta con el token de la vista previa y un motivo.</summary>
    [HttpPost("{planId:guid}/off-sale")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> WithdrawFromSale(
        Guid planId,
        [FromBody] ConfirmPlanOperationRequest request,
        CancellationToken ct
    ) =>
        SendAsync(
            userId => new WithdrawPlanFromSaleCommand(
                planId,
                userId,
                request.ConfirmationToken,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    /// <summary>Posición del plan en la vitrina (1 sale primero).</summary>
    [HttpPut("{planId:guid}/rank")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> SetRank(Guid planId, [FromBody] SetPlanRankRequest request, CancellationToken ct) =>
        SendAsync(
            userId => new SetPlanSalesRankCommand(
                planId,
                request.Rank,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    /// <summary>Destaca (o no) el plan en la vitrina.</summary>
    [HttpPut("{planId:guid}/featured")]
    [HasPermission(PlatformPermissions.CatalogManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> SetFeatured(
        Guid planId,
        [FromBody] SetPlanFeaturedRequest request,
        CancellationToken ct
    ) =>
        SendAsync(
            userId => new SetPlanFeaturedCommand(
                planId,
                request.IsFeatured,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    private async Task<IActionResult> SendAsync(Func<Guid, object> command, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(command(userId), ct);
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    private async Task<IActionResult> PreviewAsync(Guid planId, PlanOperation operation, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlanOperationPreview>>(
            new PreviewPlanOperationQuery(planId, operation),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Revisa el precio mensual/anual del plan (publica una versión nueva que supersede la anterior).
    /// No cambia entitlements, así que no dispara recálculo. Exige <c>reason</c>; el mismo precio no crea versión y un
    /// plan retirado o archivado no cambia de precio. Las oficinas vigentes cambian solo con una migración.</summary>
    [HttpPut("{planId:guid}/prices")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPrices(
        Guid planId,
        [FromBody] SetPlanPricesRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetPlanPricesCommand(
                planId,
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
    [HttpPost("{planId:guid}/prices/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceImpactPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewPrices(
        Guid planId,
        [FromBody] PriceImpactRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PriceImpactPreview>>(
            new PreviewPriceImpactQuery(
                PriceConceptKind.Plan,
                planId.ToString(),
                request.MonthlyUsd,
                request.YearlyUsd
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }
}

public sealed record SetPlanModulesRequest(IReadOnlyList<string> Modules);

public sealed record SetPlanPricesRequest(decimal MonthlyUsd, decimal YearlyUsd, string? Reason = null);

/// <summary>Precio propuesto para la vista previa de impacto (plan, add-on o asiento).</summary>
public sealed record PriceImpactRequest(decimal MonthlyUsd, decimal YearlyUsd);

public sealed record SetPlanRankRequest(int Rank);

/// <summary>Confirmación de una operación peligrosa: el token de su vista previa y el motivo (obligatorio).</summary>
public sealed record ConfirmPlanOperationRequest(string? ConfirmationToken, string? Reason);

public sealed record SetPlanFeaturedRequest(bool IsFeatured);

public sealed record CreatePlanRequest(
    string Code,
    string Name,
    string Description,
    string Tier,
    IReadOnlyList<string>? SupportedBillingCycles,
    int TrialDaysDefault
);

public sealed record UpdatePlanMetadataRequest(string Name, string Description);

public sealed record ReplaceDraftVersionRequest(
    IReadOnlyList<string>? Modules,
    IReadOnlyList<DraftFeatureInput>? Features,
    IReadOnlyList<DraftEntitlementInput>? Entitlements,
    IReadOnlyList<DraftPriceTierInput>? PriceTiers,
    int TrialDaysDefault,
    IReadOnlyList<string>? SupportedBillingCycles
);

public sealed record CreateDraftVersionRequest(int TrialDaysDefault, IReadOnlyList<string>? SupportedBillingCycles);

/// <summary>V2-F6-L06: el token de la vista previa de publicar.</summary>
public sealed record PublishVersionRequest(string? PreviewToken);
