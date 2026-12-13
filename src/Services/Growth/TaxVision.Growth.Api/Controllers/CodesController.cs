using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.GrowthIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Codes.Application.Definitions.ActivateCode;
using TaxVision.Codes.Application.Definitions.Admin;
using TaxVision.Codes.Application.Definitions.Common;
using TaxVision.Codes.Application.Definitions.CreateCodeDefinition;
using TaxVision.Codes.Application.Definitions.DiscountCap;
using TaxVision.Codes.Application.Definitions.GetCodeDetails;
using TaxVision.Codes.Application.Definitions.PublishCodeRule;
using TaxVision.Codes.Application.Definitions.ReactivateCode;
using TaxVision.Codes.Application.Definitions.RevealCodeToken;
using TaxVision.Codes.Application.Definitions.RevokeCode;
using TaxVision.Codes.Application.Definitions.RotateCodeToken;
using TaxVision.Codes.Application.Definitions.SendGiftcard;
using TaxVision.Codes.Application.Definitions.SuspendCode;
using TaxVision.Codes.Application.Definitions.UpdateCodeScopes;
using TaxVision.Codes.Application.Reservations.LateCommitReviews;
using TaxVision.Codes.Domain.Definitions;
using TaxVision.Growth.Api.Common;
using TaxVision.Growth.Api.Idempotency;
using Wolverine;
using ActorType = BuildingBlocks.ActorTypeAuthorization.ActorType;
using AllowActorTypesAttribute = BuildingBlocks.Web.ActorTypeAuthorization.AllowActorTypesAttribute;
// Alias puntual (no `using BuildingBlocks.ActorTypeAuthorization;` completo) — ese namespace
// también trae ClaimsPrincipalExtensions.TryGetTenantId/TryGetUserId, que colisionarían
// (CS0121, ambiguo) con las mismas firmas de TaxVision.Growth.Api.Common (ClaimsPrincipalExtensions
// local de Growth, que este controller sigue usando para esas dos).
using HasPermissionAttribute = BuildingBlocks.Web.ActorTypeAuthorization.HasPermissionAttribute;

namespace TaxVision.Growth.Api.Controllers;

/// <summary>
/// Administración de giftcards y códigos promocionales. REGLA DE PRODUCTO: solo la compañía (PlatformAdmin) las
/// crea y administra —afectan suscripciones y planes—; las oficinas (tenants) solo las canjean escribiendo el código
/// en el alta. AdminCrossTenant (código de plataforma acotado a un tenant) es un chequeo adicional en código.
/// </summary>
[ApiController]
[Route("growth/codes")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CodesController(
    IMessageBus bus,
    BuildingBlocks.Web.ActorTypeAuthorization.IUserPermissionsSource permissionsSource,
    IConfiguration configuration,
    BuildingBlocks.Common.ICorrelationContext correlation
) : ControllerBase
{
    public sealed record CreateCodeRequest(
        CodeOwnerScope OwnerScope,
        Guid? TenantScopeId,
        string Name,
        CodeKind Kind,
        string CodeToken,
        CodeBenefitType BenefitType,
        int? PercentageBasisPoints,
        long? FixedAmountCents,
        string? FixedAmountCurrency,
        long? MinimumPurchaseAmountCents,
        string? MinimumPurchaseCurrency,
        bool AllowStacking,
        DateTime StartsAtUtc,
        DateTime? ExpiresAtUtc,
        long? MaxRedemptions,
        long? MaxRedemptionsPerTenant,
        long? MaxRedemptionsPerSubject,
        IReadOnlyCollection<CreateCodeScopeInput>? Scopes,
        DateOnly? ExpiresOn = null,
        CodeDurationKind Duration = CodeDurationKind.Once,
        int? DurationMonths = null,
        CodeUsageContext UsableOn = CodeUsageContext.Signup,
        Guid? RestrictToTenantId = null,
        string? Reason = null
    )
    {
        public override string ToString() =>
            $"{nameof(CreateCodeRequest)} {{ OwnerScope = {OwnerScope}, Name = {Name}, "
            + $"CodeToken = <redacted>, BenefitType = {BenefitType} }}";
    }

    [HttpPost]
    [RateLimit("growth.g.codes_create")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CreateCodeDefinitionResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Create(
        CreateCodeRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var ownership = await ResolveOwnershipAsync(request, tenantId, ct);
        if (ownership is null)
            return Forbid();

        var result = await bus.InvokeAsync<Result<CreateCodeDefinitionResponse>>(
            new CreateCodeDefinitionCommand(
                ownership.Value.OwnerTenantId,
                request.OwnerScope,
                ownership.Value.TenantScopeId,
                request.Name,
                request.Kind,
                request.CodeToken,
                request.BenefitType,
                request.PercentageBasisPoints,
                request.FixedAmountCents,
                request.FixedAmountCurrency,
                request.MinimumPurchaseAmountCents,
                request.MinimumPurchaseCurrency,
                request.AllowStacking,
                request.StartsAtUtc,
                request.ExpiresAtUtc,
                request.MaxRedemptions,
                request.MaxRedemptionsPerTenant,
                request.MaxRedemptionsPerSubject,
                request.Scopes,
                actorId,
                idempotencyKey,
                request.ExpiresOn,
                request.Duration,
                request.DurationMonths,
                request.UsableOn,
                request.RestrictToTenantId,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp(),
                await FinanceApprovesAsync(ct)
            ),
            ct
        );

        return ToActionResult(result);
    }

    /// <summary>Giftcards de plataforma (más recientes primero), con su beneficio, vigencia, topes y canjes.</summary>
    [HttpGet]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.CodesRead)]
    [ProducesResponseType<BuildingBlocks.Common.PagedResult<CodeDefinitionDetailsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        [FromQuery] string? status = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<BuildingBlocks.Common.PagedResult<CodeDefinitionDetailsResponse>>>(
            new ListPlatformCodesQuery(page, size, status),
            ct
        );
        return ToActionResult(result);
    }

    /// <summary>Quién canjeó la giftcard, cuándo y cuánto se descontó.</summary>
    /// <summary><c>code</c> opcional: sin él se envía el código guardado de la giftcard.</summary>
    public sealed record SendGiftcardRequest(
        string? Code,
        string RecipientEmail,
        string? RecipientName,
        string? PersonalMessage,
        string? Reason = null
    )
    {
        public override string ToString() =>
            $"{nameof(SendGiftcardRequest)} {{ Code = <redacted>, RecipientEmail = <redacted> }}";
    }

    public sealed record SendGiftcardResponse(string Status);

    /// <summary>
    /// Envía la giftcard por correo desde la plataforma. Sin código se usa el guardado cifrado; si el administrador lo
    /// escribe, se verifica contra esta giftcard. El correo lo arma Notification a partir de un evento de integración
    /// (sin llamadas M2M); aquí solo se valida y se publica.
    /// </summary>
    [HttpPost("{codeDefinitionId:guid}/send")]
    [RateLimit("growth.g.codes_create")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<SendGiftcardResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Send(Guid codeDefinitionId, SendGiftcardRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId) || tenantId != PlatformTenant.Id)
            return Forbid();

        var receipt = await bus.InvokeAsync<Result<SendGiftcardReceipt>>(
            new SendGiftcardCommand(
                codeDefinitionId,
                request.Code,
                request.RecipientEmail,
                request.RecipientName,
                request.PersonalMessage,
                actorId,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (receipt.IsFailure)
            return StatusCode(StatusOf(receipt.Error), receipt.Error);

        var landing = (configuration["Giftcards:RedeemBaseUrl"] ?? "http://localhost:4201").TrimEnd('/');
        var value = receipt.Value;
        await bus.PublishAsync(
            new GiftcardShareRequestedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                AggregateId = codeDefinitionId,
                RecipientEmail = value.RecipientEmail,
                RecipientName = value.RecipientName,
                ValueLabel = value.ValueLabel,
                Code = value.Code,
                ExpiresAtUtc = value.ExpiresAtUtc,
                ExpiresTimeZoneId = value.ExpiresTimeZoneId,
                PersonalMessage = value.PersonalMessage,
                RedeemUrl = $"{landing}/register?gift={Uri.EscapeDataString(value.Code)}",
            }
        );

        return Accepted(new SendGiftcardResponse("Queued"));
    }

    /// <summary>Muestra el código guardado de una promoción o giftcard de plataforma. Queda en la auditoría.</summary>
    [HttpPost("{codeDefinitionId:guid}/reveal")]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<RevealCodeTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reveal(
        Guid codeDefinitionId,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<RevealCodeTokenResponse>>(
            new RevealCodeTokenQuery(
                codeDefinitionId,
                actorId,
                request?.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToSecretResult(result);
    }

    public sealed record RotateCodeTokenRequest(string? NewCode = null, string? Reason = null)
    {
        public override string ToString() => $"{nameof(RotateCodeTokenRequest)} {{ NewCode = <redacted> }}";
    }

    /// <summary>Cambia el código (sin <c>newCode</c> se genera uno); el anterior deja de servir.</summary>
    [HttpPost("{codeDefinitionId:guid}/rotate")]
    [RateLimit("growth.g.codes_revoke")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<RotateCodeTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Rotate(
        Guid codeDefinitionId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            RotateCodeTokenRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<RotateCodeTokenResponse>>(
            new RotateCodeTokenCommand(
                codeDefinitionId,
                request?.NewCode,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToSecretResult(result);
    }

    [HttpGet("{codeDefinitionId:guid}/redemptions")]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.CodesRedemptionRead)]
    [ProducesResponseType<BuildingBlocks.Common.PagedResult<CodeRedemptionRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRedemptions(
        Guid codeDefinitionId,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<BuildingBlocks.Common.PagedResult<CodeRedemptionRow>>>(
            new ListCodeRedemptionsQuery(
                codeDefinitionId,
                page,
                size,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    [HttpGet("{codeDefinitionId:guid}")]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.CodesRead)]
    [ProducesResponseType<CodeDefinitionDetailsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid codeDefinitionId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionDetailsResponse>>(
            new GetCodeDetailsQuery(tenantId, codeDefinitionId, actorId),
            ct
        );

        return ToActionResult(result);
    }

    [HttpPost("{codeDefinitionId:guid}/activate")]
    [RateLimit("growth.g.codes_activate")]
    [HasPermission(PlatformPermissions.PromotionsActivate)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionStateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Activate(
        Guid codeDefinitionId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionStateResponse>>(
            new ActivateCodeCommand(
                tenantId,
                codeDefinitionId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    [HttpPost("{codeDefinitionId:guid}/revoke")]
    [RateLimit("growth.g.codes_revoke")]
    [HasPermission(GrowthPermissions.CodesRevoke)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionStateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Revoke(
        Guid codeDefinitionId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionStateResponse>>(
            new RevokeCodeCommand(
                tenantId,
                codeDefinitionId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    /// <summary>Pausa un código activo: no cotiza ni reserva hasta reactivarlo.</summary>
    [HttpPost("{codeDefinitionId:guid}/suspend")]
    [RateLimit("growth.g.codes_revoke")]
    [HasPermission(PlatformPermissions.PromotionsActivate)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionStateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Suspend(
        Guid codeDefinitionId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionStateResponse>>(
            new SuspendCodeCommand(
                tenantId,
                codeDefinitionId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    [HttpPost("{codeDefinitionId:guid}/reactivate")]
    [RateLimit("growth.g.codes_activate")]
    [HasPermission(PlatformPermissions.PromotionsActivate)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionStateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reactivate(
        Guid codeDefinitionId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
            PlatformReasonRequest? request = null
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionStateResponse>>(
            new ReactivateCodeCommand(
                tenantId,
                codeDefinitionId,
                actorId,
                idempotencyKey,
                request?.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    public sealed record PublishRuleRequest(
        CodeBenefitType BenefitType,
        int? PercentageBasisPoints,
        long? FixedAmountCents,
        string? FixedAmountCurrency,
        long? MinimumPurchaseAmountCents,
        string? MinimumPurchaseCurrency,
        bool AllowStacking,
        CodeDurationKind Duration = CodeDurationKind.Once,
        int? DurationMonths = null,
        string? Reason = null
    );

    /// <summary>Nueva versión de la regla; lo ya cotizado o reservado conserva la anterior.</summary>
    [HttpPost("{codeDefinitionId:guid}/rules")]
    [RateLimit("growth.g.codes_create")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionDetailsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PublishRule(
        Guid codeDefinitionId,
        PublishRuleRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionDetailsResponse>>(
            new PublishCodeRuleCommand(
                tenantId,
                codeDefinitionId,
                request.BenefitType,
                request.PercentageBasisPoints,
                request.FixedAmountCents,
                request.FixedAmountCurrency,
                request.MinimumPurchaseAmountCents,
                request.MinimumPurchaseCurrency,
                request.AllowStacking,
                request.Duration,
                request.DurationMonths,
                actorId,
                idempotencyKey,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp(),
                await FinanceApprovesAsync(ct)
            ),
            ct
        );
        return ToActionResult(result);
    }

    /// <summary>Tope de descuento vigente (D-38): por encima, la regla la aprueba Finanzas.</summary>
    [HttpGet("discount-cap")]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.CodesRead)]
    [ProducesResponseType<CodeDiscountCapResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDiscountCap(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<CodeDiscountCapResponse>>(new GetCodeDiscountCapQuery(), ct);
        return ToActionResult(result);
    }

    public sealed record UpdateDiscountCapRequest(
        int MaxPercentageBasisPoints,
        long MaxFixedAmountCents,
        string? Reason = null
    );

    /// <summary>Solo Finanzas cambia el tope; queda en la auditoría de plataforma con su motivo.</summary>
    [HttpPut("discount-cap")]
    [RateLimit("growth.g.codes_create")]
    [HasPermission(PlatformPermissions.PromotionsDiscountsApprove)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDiscountCapResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateDiscountCap(UpdateDiscountCapRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<CodeDiscountCapResponse>>(
            new UpdateCodeDiscountCapCommand(
                actorId,
                request.MaxPercentageBasisPoints,
                request.MaxFixedAmountCents,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    public sealed record UpdateScopesRequest(IReadOnlyCollection<CreateCodeScopeInput> Scopes, string? Reason = null);

    /// <summary>Reemplaza todos los alcances del código (plan, oferta, producto, oficina o sujeto).</summary>
    [HttpPut("{codeDefinitionId:guid}/scopes")]
    [RateLimit("growth.g.codes_create")]
    [HasPermission(GrowthPermissions.CodesManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<CodeDefinitionDetailsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateScopes(
        Guid codeDefinitionId,
        UpdateScopesRequest request,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CodeDefinitionDetailsResponse>>(
            new UpdateCodeScopesCommand(
                tenantId,
                codeDefinitionId,
                request.Scopes ?? [],
                actorId,
                idempotencyKey,
                request.Reason ?? string.Empty,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    /// <summary>Commits tardíos pendientes de revisión (GRW-1). Solo PlatformAdmin; la resolución es manual.</summary>
    [HttpGet("late-commit-reviews")]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("growth.f.codes_read")]
    [HasPermission(GrowthPermissions.AdminCrossTenant)]
    [ProducesResponseType<IReadOnlyList<LateCommitReviewResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPendingLateCommitReviews(CancellationToken ct, [FromQuery] int take = 50)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<LateCommitReviewResponse>>>(
            new ListPendingLateCommitReviewsQuery(take),
            ct
        );
        return ToActionResult(result);
    }

    /// <summary><c>reason</c> obligatorio (10–500); <c>note</c> queda como alias del contrato anterior.</summary>
    public sealed record ForceCommitLateReservationRequest(string? Reason = null, string? Note = null);

    /// <summary>Da por bueno un canje tardío (GRW-1). Solo prospera si PaymentApp confirma el pago; deja auditoría.</summary>
    [HttpPost("late-commit-reviews/{reviewId:guid}/force-commit")]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("growth.g.codes_revoke")]
    [HasPermission(GrowthPermissions.AdminCrossTenant)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [ProducesResponseType<ForceCommitLateReservationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ForceCommitLateReservation(
        Guid reviewId,
        ForceCommitLateReservationRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var actorId) || tenantId != PlatformTenant.Id)
            return Forbid();

        var result = await bus.InvokeAsync<Result<ForceCommitLateReservationResponse>>(
            new ForceCommitLateReservationCommand(
                reviewId,
                actorId,
                request.Reason ?? request.Note,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToActionResult(result);
    }

    private async Task<(Guid OwnerTenantId, Guid? TenantScopeId)?> ResolveOwnershipAsync(
        CreateCodeRequest request,
        Guid callerTenantId,
        CancellationToken ct
    )
    {
        if (request.OwnerScope == CodeOwnerScope.Tenant)
        {
            if (
                callerTenantId == PlatformTenant.Id
                || request.TenantScopeId is not null && request.TenantScopeId != callerTenantId
            )
                return null;

            return (callerTenantId, callerTenantId);
        }

        if (request.OwnerScope != CodeOwnerScope.Platform || callerTenantId != PlatformTenant.Id)
            return null;

        if (
            request.TenantScopeId is not null
            && !await permissionsSource.HasPermissionAsync(User, GrowthPermissions.AdminCrossTenant, ct)
        )
            return null;

        return (PlatformTenant.Id, request.TenantScopeId);
    }

    // D-38: el permiso de Finanzas para pasar el tope o cambiar un código activo.
    private Task<bool> FinanceApprovesAsync(CancellationToken ct) =>
        permissionsSource.HasPermissionAsync(User, PlatformPermissions.PromotionsDiscountsApprove, ct);

    private IActionResult ToActionResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(HttpStatusOf(result.Error), result.Error);

    // Falta la aprobación de Finanzas: 403, no 400.
    private static int HttpStatusOf(Error error) =>
        error.Code
            is "Codes.CodeRuleVersion.DiscountApprovalRequired"
                or "Codes.CodeDefinition.LiveRuleApprovalRequired"
            ? StatusCodes.Status403Forbidden
            : error.ToHttpStatusCode();

    // La respuesta lleva el código en claro: que nadie la guarde en caché.
    private IActionResult ToSecretResult<T>(Result<T> result)
    {
        Response.Headers.CacheControl = "no-store";
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Sin código guardado (o ilegible) el remedio es rotarlo: 409.
    private static int StatusOf(Error error) =>
        error.Code
            is "Codes.RevealToken.NotStored"
                or "Codes.RevealToken.Unreadable"
                or "Codes.SendGiftcard.CodeNotStored"
                or "Codes.SendGiftcard.CodeUnreadable"
                or "Codes.Definition.RotateNotAllowed"
            ? StatusCodes.Status409Conflict
            : error.ToHttpStatusCode();
}
