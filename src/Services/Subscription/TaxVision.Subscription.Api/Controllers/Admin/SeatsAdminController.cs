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
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Seats.Commands.SetSeatPrices;
using TaxVision.Subscription.Application.Seats.Queries.GetSeatPrices;
using TaxVision.Subscription.Domain.Pricing;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>Autoría del catálogo GLOBAL de precios de asiento — solo PlatformAdmin.</summary>
[ApiController]
[Route("admin/subscription/seats")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class SeatsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>PRICE-GAP-06: precios vigentes de cada tipo de asiento y su edición.</summary>
    [HttpGet("prices")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<SeatPriceResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPrices(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<SeatPriceResponse>>>(new GetSeatPricesQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Precio nuevo de un tipo de asiento: edición nueva (las altas la pagan ya; las vigentes solo con una
    /// migración de precio). Exige <c>reason</c>; el mismo precio no crea edición.</summary>
    [HttpPut("{seatType}/prices")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPrices(
        string seatType,
        [FromBody] SetSeatPricesRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SetSeatPricesCommand(
                seatType,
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
    [HttpPost("{seatType}/prices/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceImpactPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewPrices(
        string seatType,
        [FromBody] PriceImpactRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PriceImpactPreview>>(
            new PreviewPriceImpactQuery(PriceConceptKind.Seat, seatType, request.MonthlyUsd, request.YearlyUsd),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }
}

public sealed record SetSeatPricesRequest(decimal MonthlyUsd, decimal YearlyUsd, string? Reason = null);
