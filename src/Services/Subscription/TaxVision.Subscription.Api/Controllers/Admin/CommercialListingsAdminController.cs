using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Admin.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// V2-F6-L07 — listados comerciales de plataforma: migraciones de suscriptores y de precio, revisiones de catálogo
/// aplicadas, excepciones con filtros, descuentos vigentes y el detalle de un add-on. Solo lectura; tope de 100 por
/// página y total.
/// </summary>
[ApiController]
[Route("admin/subscription")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CommercialListingsAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("plans/{planId:guid}/migrations")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<SubscriberMigrationSummaryResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListSubscriberMigrations(
        Guid planId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    ) =>
        Send<PagedResult<SubscriberMigrationSummaryResponse>>(
            new ListSubscriberMigrationsQuery(planId, page, pageSize),
            ct
        );

    [HttpGet("price-migrations")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<PriceMigrationSummaryResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListPriceMigrations(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    ) => Send<PagedResult<PriceMigrationSummaryResponse>>(new ListPriceMigrationsQuery(page, pageSize), ct);

    /// <summary>Revisiones del catálogo por código ya aplicadas, la más nueva primero.</summary>
    [HttpGet("catalog/revisions")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<AppliedCatalogRevisionResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListCatalogRevisions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    ) => Send<PagedResult<AppliedCatalogRevisionResponse>>(new ListAppliedCatalogRevisionsQuery(page, pageSize), ct);

    /// <summary>Excepciones de todas las oficinas con filtros opcionales; las que vencen antes, primero.</summary>
    [HttpGet("overrides/search")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<EntitlementOverrideAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> SearchOverrides(
        [FromQuery] DateTime? expiringBefore,
        [FromQuery] string? key,
        [FromQuery] Guid? tenantId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    ) =>
        Send<PagedResult<EntitlementOverrideAdminResponse>>(
            new SearchEntitlementOverridesQuery(
                expiringBefore?.ToUniversalTime(),
                key,
                tenantId,
                page,
                pageSize,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

    /// <summary>Descuentos vigentes de todas las oficinas, el más nuevo primero.</summary>
    [HttpGet("discounts")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<ActiveDiscountAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListActiveDiscounts(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    ) => Send<PagedResult<ActiveDiscountAdminResponse>>(new ListActiveDiscountsQuery(page, pageSize), ct);

    /// <summary>Un add-on con sus compras vigentes en todas las oficinas.</summary>
    [HttpGet("addons/{addOnId:guid}")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<AddOnDefinitionDetailAdminResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAddOn(Guid addOnId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<AddOnDefinitionDetailAdminResponse>>(
            new GetAddOnDefinitionAdminQuery(addOnId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    private async Task<IActionResult> Send<T>(object query, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<T>>(query, ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
