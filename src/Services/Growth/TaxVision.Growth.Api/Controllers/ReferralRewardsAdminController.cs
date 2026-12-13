using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Growth.Api.Idempotency;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Admin;
using TaxVision.Referrals.Application.Rewards.ReversalReview;
using TaxVision.Referrals.Application.Rewards.ReversalSettings;
using TaxVision.Referrals.Application.Rewards.ReviewRewardCase;
using Wolverine;
using ActorType = BuildingBlocks.ActorTypeAuthorization.ActorType;
using AllowActorTypesAttribute = BuildingBlocks.Web.ActorTypeAuthorization.AllowActorTypesAttribute;
using HasPermissionAttribute = BuildingBlocks.Web.ActorTypeAuthorization.HasPermissionAttribute;

namespace TaxVision.Growth.Api.Controllers;

/// <summary>
/// Revisión de premios de referidos (PlatformAdmin): ver la cola, retener un premio sospechoso (aún no acreditado),
/// darle el visto bueno o rechazarlo; decidir las reversas que el Wallet no aplicó (reintentar o dar por perdidas) y
/// editar sus reglas (ventana e intentos, D-90). Una oficina nunca llega aquí. El premio es de la oficina referidora: el comando
/// corre con SU tenant en contexto y el del llamador se restaura al terminar.
/// </summary>
[ApiController]
[Route("growth/referrals/admin/rewards")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ReferralRewardsAdminController(IMessageBus bus, ICorrelationContext correlation) : ControllerBase
{
    public sealed record ReviewRequest(Guid TenantId, string Reason);

    public sealed record UpdateReversalSettingsRequest(
        int ReversalWindowDays,
        int MaxReversalAttempts,
        string? Reason = null
    );

    [HttpGet]
    [RateLimit("growth.f.referral_read")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [ProducesResponseType<PagedResult<ReferralRewardAdminRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken ct,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20
    )
    {
        if (!this.TryGetTenantAndUser(out var callerTenant, out _) || callerTenant != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<PagedResult<ReferralRewardAdminRow>>>(
            new ListReferralRewardsAdminQuery(status, page, size),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Retiene un premio aún no acreditado para revisarlo.</summary>
    [HttpPost("{rewardCaseId:guid}/flag")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ReviewRewardCaseResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> Flag(Guid rewardCaseId, ReviewRequest request, CancellationToken ct) =>
        ReviewAsync(rewardCaseId, request, RewardReviewAction.Flag, ct);

    /// <summary>Visto bueno: el premio vuelve a la cola y se acredita al vencer su espera.</summary>
    [HttpPost("{rewardCaseId:guid}/release")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ReviewRewardCaseResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> Release(Guid rewardCaseId, ReviewRequest request, CancellationToken ct) =>
        ReviewAsync(rewardCaseId, request, RewardReviewAction.Release, ct);

    /// <summary>Rechazo: el premio se cancela y no se acredita.</summary>
    [HttpPost("{rewardCaseId:guid}/reject")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ReviewRewardCaseResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> Reject(Guid rewardCaseId, ReviewRequest request, CancellationToken ct) =>
        ReviewAsync(rewardCaseId, request, RewardReviewAction.Reject, ct);

    /// <summary>Reglas de reversa vigentes: ventana en días desde el crédito y tope de intentos al Wallet.</summary>
    [HttpGet("reversal-settings")]
    [RateLimit("growth.f.referral_read")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [ProducesResponseType<ReferralReversalSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReversalSettings(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var callerTenant, out _) || callerTenant != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<ReferralReversalSettingsResponse>>(
            new GetReferralReversalSettingsQuery(),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Cambia la ventana o el tope de intentos; queda en la auditoría de plataforma con su motivo.</summary>
    [HttpPut("reversal-settings")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<ReferralReversalSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateReversalSettings(UpdateReversalSettingsRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var callerTenant, out var actorId) || callerTenant != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<ReferralReversalSettingsResponse>>(
            new UpdateReferralReversalSettingsCommand(
                actorId,
                request.ReversalWindowDays,
                request.MaxReversalAttempts,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Reversa en revisión: se vuelve a pedir al Wallet con los intentos en cero.</summary>
    [HttpPost("{rewardCaseId:guid}/retry-reversal")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ReviewRewardCaseResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> RetryReversal(Guid rewardCaseId, ReviewRequest request, CancellationToken ct) =>
        ResolveReversalAsync(rewardCaseId, request, RewardReversalDecision.Retry, ct);

    /// <summary>Reversa en revisión: se da por perdida y el crédito se queda en el Wallet.</summary>
    [HttpPost("{rewardCaseId:guid}/write-off")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsRewardManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ReviewRewardCaseResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> WriteOffReversal(Guid rewardCaseId, ReviewRequest request, CancellationToken ct) =>
        ResolveReversalAsync(rewardCaseId, request, RewardReversalDecision.WriteOff, ct);

    private async Task<IActionResult> ResolveReversalAsync(
        Guid rewardCaseId,
        ReviewRequest request,
        RewardReversalDecision decision,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var callerTenant, out var actorId) || callerTenant != PlatformTenant.Id)
            return Forbid();
        if (request.TenantId == Guid.Empty)
            return BadRequest(
                new Error("ReferralReward.InvalidTenant", "The office that owns the reward is required.")
            );

        var caller = bus.TenantId;
        bus.TenantId = request.TenantId.ToString();
        try
        {
            var result = await bus.InvokeAsync<Result<ResolveRewardReversalResult>>(
                new ResolveRewardReversalCommand(
                    request.TenantId,
                    rewardCaseId,
                    decision,
                    request.Reason,
                    actorId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            );
            if (result.IsFailure)
                return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

            // Ya guardado: si esta publicación falla, el worker vuelve a pedir la reversa pasado un rato.
            if (result.Value.Request is { } reversal)
                await bus.PublishAsync(
                    TaxVision.Growth.Infrastructure.Messaging.WalletCreditRequestEvents.ToEvent(reversal)
                );

            return Ok(new ReviewRewardCaseResult(result.Value.RewardCaseId, result.Value.Status));
        }
        finally
        {
            bus.TenantId = caller;
        }
    }

    private async Task<IActionResult> ReviewAsync(
        Guid rewardCaseId,
        ReviewRequest request,
        RewardReviewAction action,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var callerTenant, out var actorId) || callerTenant != PlatformTenant.Id)
            return Forbid();
        if (request.TenantId == Guid.Empty)
            return BadRequest(
                new Error("ReferralReward.InvalidTenant", "The office that owns the reward is required.")
            );

        var caller = bus.TenantId;
        bus.TenantId = request.TenantId.ToString();
        try
        {
            // El aviso del rechazo lo publica el handler, en su misma transacción.
            var result = await bus.InvokeAsync<Result<ReviewRewardCaseResult>>(
                new ReviewRewardCaseCommand(
                    request.TenantId,
                    rewardCaseId,
                    action,
                    request.Reason,
                    actorId,
                    correlation.CorrelationId,
                    Operator: HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            );
            if (result.IsFailure)
                return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

            return Ok(result.Value);
        }
        finally
        {
            bus.TenantId = caller;
        }
    }
}
