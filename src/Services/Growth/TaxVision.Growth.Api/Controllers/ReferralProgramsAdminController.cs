using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Growth.Api.Common;
using TaxVision.Referrals.Application.Admin;
using TaxVision.Referrals.Application.Programs.ActivateTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.Common;
using TaxVision.Referrals.Application.Programs.CreateTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.SuspendTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.UpdateTenantReferralProgramPolicy;
using Wolverine;
using ActorType = BuildingBlocks.ActorTypeAuthorization.ActorType;
using AllowActorTypesAttribute = BuildingBlocks.Web.ActorTypeAuthorization.AllowActorTypesAttribute;
using HasPermissionAttribute = BuildingBlocks.Web.ActorTypeAuthorization.HasPermissionAttribute;

namespace TaxVision.Growth.Api.Controllers;

/// <summary>
/// Administración del programa de referidos de plataforma (PlatformAdmin): crear, cambiar la política
/// (% del plan que gana el referidor, tope, espera, cupo anual), activar y suspender. Una oficina nunca
/// llega aquí: el programa es de la plataforma, no del tenant.
/// </summary>
[ApiController]
[Route("growth/referrals/programs")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ReferralProgramsAdminController(IMessageBus bus) : ControllerBase
{
    public sealed record CreateProgramRequest(
        string ProgramCode,
        string Name,
        DateTime? StartsAtUtc,
        DateTime? EndsAtUtc,
        TenantReferralProgramPolicyInput? Policy,
        string? Reason = null
    );

    /// <summary>Los mismos campos de la política, más el motivo del operador.</summary>
    public sealed record UpdatePolicyRequest(
        int? AttributionWindowDays = null,
        long? MinimumPaymentAmountCents = null,
        string? MinimumPaymentCurrency = null,
        int? WaitingPeriodDays = null,
        int? MaximumRewardsPerReferrerPerCalendarYear = null,
        TaxVision.Referrals.Domain.Rewards.ReferralRewardType? RewardType = null,
        string? RewardDefinitionKey = null,
        int? RewardBasisPoints = null,
        long? RewardCapCents = null,
        string? RewardCurrency = null,
        string? Reason = null
    )
    {
        public TenantReferralProgramPolicyInput ToPolicy() =>
            new(
                AttributionWindowDays,
                MinimumPaymentAmountCents,
                MinimumPaymentCurrency,
                WaitingPeriodDays,
                MaximumRewardsPerReferrerPerCalendarYear,
                RewardType,
                RewardDefinitionKey,
                RewardBasisPoints,
                RewardCapCents,
                RewardCurrency
            );
    }

    /// <summary>Programas de la plataforma (también los Draft), del más nuevo al más viejo. <c>status</c>: Draft,
    /// Active, Suspended o Retired; <c>size</c> 1–100.</summary>
    [HttpGet]
    [RateLimit("growth.f.referral_read")]
    // Permiso de plataforma: referrals.program.read es de la oficina y ningún operador lo tiene.
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [ProducesResponseType<PagedResult<TenantReferralProgramResult>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken ct,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<TenantReferralProgramResult>>>(
            new ListReferralProgramsAdminQuery(status, page, size),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Un programa por id: mismo DTO que las escrituras; 404 <c>ReferralProgram.NotFound</c>.</summary>
    [HttpGet("{programId:guid}")]
    [RateLimit("growth.f.referral_read")]
    // Permiso de plataforma: referrals.program.read es de la oficina y ningún operador lo tiene.
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [ProducesResponseType<TenantReferralProgramResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid programId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<TenantReferralProgramResult>>(
            new GetReferralProgramAdminQuery(programId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<TenantReferralProgramResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Create(
        CreateProgramRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TenantReferralProgramResult>>(
            new CreateTenantReferralProgramCommand(
                request.ProgramCode,
                request.Name,
                request.StartsAtUtc ?? DateTime.UtcNow,
                request.EndsAtUtc,
                request.Policy,
                actorId,
                idempotencyKey,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Nueva versión de la política. Los campos omitidos conservan su valor actual; los premios ya
    /// solicitados conservan su snapshot y solo cambian los que se califiquen después.</summary>
    [HttpPut("{programId:guid}/policy")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<TenantReferralProgramResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePolicy(
        Guid programId,
        UpdatePolicyRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TenantReferralProgramResult>>(
            new UpdateTenantReferralProgramPolicyCommand(
                programId,
                request.ToPolicy(),
                actorId,
                idempotencyKey,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{programId:guid}/activate")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<TenantReferralProgramResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Activate(
        Guid programId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TenantReferralProgramResult>>(
            new ActivateTenantReferralProgramCommand(
                programId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{programId:guid}/suspend")]
    [RateLimit("growth.g.referral_program_admin")]
    [HasPermission(GrowthPermissions.ReferralsProgramManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<TenantReferralProgramResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Suspend(
        Guid programId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TenantReferralProgramResult>>(
            new SuspendTenantReferralProgramCommand(
                programId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
