using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.Catalog.PriceMigrations;
using TaxVision.Subscription.Domain.Pricing;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// PRC-01 — llevar a las oficinas que ya tienen un add-on o un tipo de asiento a su edición de precio vigente. Entra en
/// la primera renovación de cada oficina tras el aviso (30 a 365 días); lo ya pagado no cambia. Iniciar exige el token
/// de la vista previa y un motivo; el trabajo lo hace un job, una oficina por transacción, y cada oficina recibe un
/// <c>SubscriptionPriceChangeScheduledIntegrationEvent</c>. Los planes usan la migración de suscriptores.
/// </summary>
[ApiController]
[Route("admin/subscription")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PriceMigrationsAdminController(IMessageBus bus) : ControllerBase
{
    [HttpPost("addons/{addOnId:guid}/price-migrations/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceMigrationPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> PreviewAddOn(
        Guid addOnId,
        [FromBody] PriceMigrationPreviewRequest request,
        CancellationToken ct
    ) => PreviewAsync(PriceConceptKind.AddOn, addOnId.ToString(), request, ct);

    [HttpPost("addons/{addOnId:guid}/price-migrations")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public Task<IActionResult> StartAddOn(
        Guid addOnId,
        [FromBody] StartPriceMigrationRequest request,
        CancellationToken ct
    ) => StartAsync(PriceConceptKind.AddOn, addOnId.ToString(), request, ct);

    [HttpPost("seats/{seatType}/price-migrations/preview")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceMigrationPreview>(StatusCodes.Status200OK)]
    public Task<IActionResult> PreviewSeat(
        string seatType,
        [FromBody] PriceMigrationPreviewRequest request,
        CancellationToken ct
    ) => PreviewAsync(PriceConceptKind.Seat, seatType, request, ct);

    [HttpPost("seats/{seatType}/price-migrations")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public Task<IActionResult> StartSeat(
        string seatType,
        [FromBody] StartPriceMigrationRequest request,
        CancellationToken ct
    ) => StartAsync(PriceConceptKind.Seat, seatType, request, ct);

    /// <summary>Estado de la migración de precio y el resultado por oficina.</summary>
    [HttpGet("price-migrations/{migrationId:guid}")]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PriceMigrationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid migrationId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PriceMigrationResponse>>(new GetPriceMigrationQuery(migrationId), ct);
        return result.IsSuccess ? Ok(result.Value) : MigrationErrors.ToResponse(this, result.Error);
    }

    /// <summary>Las oficinas que todavía no renovaron vuelven a su precio. Exige motivo.</summary>
    [HttpPost("price-migrations/{migrationId:guid}/cancel")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(
        Guid migrationId,
        [FromBody] CancelPriceMigrationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new CancelPriceMigrationCommand(
                migrationId,
                request.Reason,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : MigrationErrors.ToResponse(this, result.Error);
    }

    private async Task<IActionResult> PreviewAsync(
        PriceConceptKind kind,
        string key,
        PriceMigrationPreviewRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PriceMigrationPreview>>(
            new PreviewPriceMigrationQuery(kind, key, request.NoticeDays),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : MigrationErrors.ToResponse(this, result.Error);
    }

    private async Task<IActionResult> StartAsync(
        PriceConceptKind kind,
        string key,
        StartPriceMigrationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<Guid>>(
            new StartPriceMigrationCommand(
                kind,
                key,
                request.NoticeDays,
                request.Reason,
                request.PreviewToken,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { migrationId = result.Value }, new { id = result.Value })
            : MigrationErrors.ToResponse(this, result.Error);
    }
}

public sealed record PriceMigrationPreviewRequest(int NoticeDays = 30);

public sealed record StartPriceMigrationRequest(int NoticeDays, string? Reason, string? PreviewToken);

public sealed record CancelPriceMigrationRequest(string? Reason);
