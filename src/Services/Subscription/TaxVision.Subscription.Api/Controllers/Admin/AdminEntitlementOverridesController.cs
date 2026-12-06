using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Entitlements.Overrides;
using TaxVision.Subscription.Domain.Subscriptions;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// Plan a la medida: el PlatformAdmin fija para UNA oficina el valor de un límite (almacenamiento, usuarios,
/// módulos vendibles, reuniones…) encima de su plan. No cambia lo que se cobra. Cada cambio pide motivo, queda
/// auditado con el actor y recalcula la oficina; quitarlo la devuelve a su plan. Una feature o un módulo va por
/// <c>features/{key}</c>, con el permiso de conceder features.
/// </summary>
[ApiController]
[PlatformTenantRouteGuard]
[Route("admin/subscription/tenants/{tenantId:guid}/overrides")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminEntitlementOverridesController(IMessageBus bus) : ControllerBase
{
    /// <summary><c>expiresAtUtc</c> null = hasta que se quite a mano.</summary>
    public sealed record SetOverrideRequest(string Value, string Reason, DateTime? ExpiresAtUtc);

    public sealed record RemoveOverrideRequest(string Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<TenantEntitlementOverrideView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<TenantEntitlementOverrideView>>>(
            new GetTenantEntitlementOverridesQuery(tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("{key}")]
    [HasPermission(PlatformPermissions.SubscriptionsOverridesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<TenantEntitlementOverrideView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> Set(Guid tenantId, string key, SetOverrideRequest request, CancellationToken ct) =>
        SetAsync(tenantId, key, request, canGrantFeatures: false, ct);

    [HttpDelete("{key}")]
    [HasPermission(PlatformPermissions.SubscriptionsOverridesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Remove(
        Guid tenantId,
        string key,
        [FromBody] RemoveOverrideRequest request,
        CancellationToken ct
    ) => RemoveAsync(tenantId, key, request, canGrantFeatures: false, ct);

    /// <summary>V2-F6-L13: lo mismo que el DELETE, por POST con el motivo en el cuerpo.</summary>
    [HttpPost("{key}/remove")]
    [HasPermission(PlatformPermissions.SubscriptionsOverridesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> RemoveWithReason(
        Guid tenantId,
        string key,
        [FromBody] RemoveOverrideRequest request,
        CancellationToken ct
    ) => RemoveAsync(tenantId, key, request, canGrantFeatures: false, ct);

    /// <summary>V2-F6-L01: conceder una feature o un módulo, con su propio permiso.</summary>
    [HttpPut("features/{key}")]
    [HasPermission(SubscriptionPermissions.EntitlementsGrantFeature)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<TenantEntitlementOverrideView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetFeature(
        Guid tenantId,
        string key,
        SetOverrideRequest request,
        CancellationToken ct
    )
    {
        var feature = FeatureGrantAuthority.EnsureFeatureKey(key);
        return feature.IsFailure
            ? BadRequest(feature.Error)
            : await SetAsync(tenantId, key, request, canGrantFeatures: true, ct);
    }

    /// <summary>V2-F6-L01: quitar una feature o un módulo concedido, con el mismo permiso.</summary>
    [HttpDelete("features/{key}")]
    [HasPermission(SubscriptionPermissions.EntitlementsGrantFeature)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveFeature(
        Guid tenantId,
        string key,
        [FromBody] RemoveOverrideRequest request,
        CancellationToken ct
    )
    {
        var feature = FeatureGrantAuthority.EnsureFeatureKey(key);
        return feature.IsFailure
            ? BadRequest(feature.Error)
            : await RemoveAsync(tenantId, key, request, canGrantFeatures: true, ct);
    }

    /// <summary>V2-F6-L13: quitar una feature por POST con el motivo en el cuerpo.</summary>
    [HttpPost("features/{key}/remove")]
    [HasPermission(SubscriptionPermissions.EntitlementsGrantFeature)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveFeatureWithReason(
        Guid tenantId,
        string key,
        [FromBody] RemoveOverrideRequest request,
        CancellationToken ct
    )
    {
        var feature = FeatureGrantAuthority.EnsureFeatureKey(key);
        return feature.IsFailure
            ? BadRequest(feature.Error)
            : await RemoveAsync(tenantId, key, request, canGrantFeatures: true, ct);
    }

    private async Task<IActionResult> SetAsync(
        Guid tenantId,
        string key,
        SetOverrideRequest request,
        bool canGrantFeatures,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TenantEntitlementOverrideView>>(
            new SetTenantEntitlementOverrideCommand(
                tenantId,
                key,
                request.Value,
                request.Reason,
                request.ExpiresAtUtc,
                actorId,
                canGrantFeatures,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    private async Task<IActionResult> RemoveAsync(
        Guid tenantId,
        string key,
        RemoveOverrideRequest request,
        bool canGrantFeatures,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RemoveTenantEntitlementOverrideCommand(
                tenantId,
                key,
                request.Reason,
                actorId,
                canGrantFeatures,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Una feature por el endpoint general: 403, se concede por features/{key}.
    private static int StatusOf(Error error) =>
        error.Code == FeatureGrantAuthority.NotPermittedCode
            ? StatusCodes.Status403Forbidden
            : error.ToHttpStatusCode();
}
