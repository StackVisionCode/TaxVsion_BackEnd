using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Idempotency;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Admin.Commands;
using TaxVision.Auth.Onboarding.Application.Admin.Queries;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>PayFlow (Fase 17) — administración de onboardings en ManualReview/ProvisioningFailed.
/// PlatformAdmin-only: el tenant todavía no existe en la mayoría de los casos, "cross-tenant" ni
/// siquiera aplica acá.</summary>
[ApiController]
[Route("auth/onboarding/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class OnboardingAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.f.onboarding_admin_read")]
    [ProducesResponseType<PagedResult<OnboardingAdminSummaryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] TenantOnboardingStatus? status,
        [FromQuery] SignUpAdminView? view,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int limit = 50,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<OnboardingAdminSummaryResponse>>>(
            new GetOnboardingsAdminQuery(status, page, limit, view, search),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Altas cobradas cuya oficina no está lista, por etapa.</summary>
    [HttpGet("summary")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.f.onboarding_admin_read")]
    [ProducesResponseType<PaidSignUpCounts>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PaidSignUpCounts>>(new GetPaidSignUpCountsAdminQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.f.onboarding_admin_read")]
    [ProducesResponseType<OnboardingAdminDetailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<OnboardingAdminDetailResponse>>(
            new GetOnboardingAdminDetailQuery(id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/resume")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new ResumeOnboardingAdminCommand(id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record UpdateAndResumeRequest(string? Subdomain, Guid? PlanId);

    [HttpPost("{id:guid}/update-and-resume")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> UpdateAndResume(
        Guid id,
        [FromBody] UpdateAndResumeRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result>(
            new UpdateAndResumeOnboardingAdminCommand(
                id,
                request.Subdomain,
                request.PlanId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ForceCompleteRequest(string Reason);

    [HttpPost("{id:guid}/force-complete")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> ForceComplete(
        Guid id,
        [FromBody] ForceCompleteRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result>(
            new ForceCompleteOnboardingAdminCommand(id, request.Reason, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/resend-receipt")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> ResendReceipt(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new ResendOnboardingReceiptAdminCommand(id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Mantenimiento: completa en PaymentApp los pagos de alta viejos que quedaron sin oficina ni recibo.
    /// Idempotente: se puede correr más de una vez.</summary>
    [HttpPost("replay-payment-links")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> ReplayPaymentLinks(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<int>>(
            new ReplayOnboardingPaymentLinksAdminCommand(HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess
            ? Ok(new { replayed = result.Value })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ReasonRequest(string Reason);

    /// <summary>OBF-3.1 — reemite el email "completa tu oficina" con un token nuevo de 7 días. Para
    /// onboardings pagados en RegistrationPending/PaymentCompleted (link vencido, email borrado,
    /// scheduler quemó el intento). Para Expired usar <see cref="Reactivate"/>.</summary>
    [HttpPost("{id:guid}/resend-registration-email")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> ResendRegistrationEmail(
        Guid id,
        [FromBody] ReasonRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var adminUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ResendOnboardingRegistrationEmailAdminCommand(
                id,
                request.Reason,
                adminUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>OBF-3.1 — rescata un onboarding Expired que YA pagó. Reinicia Status a RegistrationPending,
    /// rejuvenece CreatedAtUtc (para que el sweeper no lo vuelva a Expired), emite token nuevo y publica el
    /// email de registro.</summary>
    [HttpPost("{id:guid}/reactivate")]
    [HasPermission(PlatformPermissions.OnboardingManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    public async Task<IActionResult> Reactivate(Guid id, [FromBody] ReasonRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var adminUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReactivateExpiredOnboardingAdminCommand(
                id,
                request.Reason,
                adminUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelAndRefundRequest(string Reason, string Confirmation);

    [HttpPost("{id:guid}/cancel-and-refund")]
    [HasPermission(PlatformPermissions.OnboardingRefund)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    // Categoría M (dispara reembolso Stripe real) — ver AuthOnboardingAdminCancelRefund.
    [RateLimit("auth.m.onboarding_admin_cancel_refund")]
    public async Task<IActionResult> CancelAndRefund(
        Guid id,
        [FromBody] CancelAndRefundRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var adminUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new CancelAndRefundOnboardingAdminCommand(
                id,
                request.Reason,
                request.Confirmation,
                adminUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
