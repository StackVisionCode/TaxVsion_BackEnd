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
using TaxVision.Subscription.Application.RateLimiting;
using TaxVision.Subscription.Application.RateLimiting.Commands.UpsertPlanRateLimit;
using TaxVision.Subscription.Application.RateLimiting.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>CAT-F2.6 — Autoría de multiplicadores de rate-limit por plan — solo PlatformAdmin.
/// Un plan nuevo creado por la admin API (F2.3) no trae multiplicadores sembrados: el admin los
/// agrega vía <c>PUT /{planCode}/categories/{category}</c>. La ausencia de fila implica multiplicador 1.0
/// (semántica original de <see cref="BuildingBlocks.RateLimiting.RateLimitCategory"/>).</summary>
[ApiController]
[Route("admin/subscription/plans/{planCode}/rate-limits")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlanRateLimitsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Lista todas las filas (planCode, category) sembradas para el plan.</summary>
    [HttpGet]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(typeof(IReadOnlyList<PlanRateLimitResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(string planCode, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PlanRateLimitResponse>>>(
            new GetPlanRateLimitsByPlanQuery(planCode),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>D12/D13 — vista previa de un cambio de la fila: actual (la fila o el perfil por defecto), propuesto, si
    /// es una baja y cuántas oficinas del plan la sentirían. No cambia nada.</summary>
    [HttpPost("categories/{category}/preview")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<RateLimitChangePreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(
        string planCode,
        string category,
        [FromBody] UpsertPlanRateLimitRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<RateLimitChangePreview>>(
            new PreviewPlanRateLimitChangeQuery(
                planCode,
                category,
                request.MultiplierOverride,
                request.HardOverridePerMinute
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Upsert — actualiza la fila si existe, la crea si no. Nunca por debajo de 1.0; bajar el cupo (o fijar,
    /// bajar o quitar un cupo fijo) exige el token de la vista previa y un motivo.</summary>
    [HttpPut("categories/{category}")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Upsert(
        string planCode,
        string category,
        [FromBody] UpsertPlanRateLimitRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpsertPlanRateLimitCommand(
                planCode,
                category,
                request.MultiplierOverride,
                request.HardOverridePerMinute,
                userId,
                request.ConfirmationToken,
                request.Reason,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }
}

public sealed record UpsertPlanRateLimitRequest(
    decimal MultiplierOverride,
    int? HardOverridePerMinute,
    string? ConfirmationToken = null,
    string? Reason = null
);
