using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.PaymentApp.Api.Common;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.PlatformProviders;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;
using TaxVision.PaymentApp.Application.SaaSPayments.Queries;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Domain.Webhooks;
using Wolverine;

namespace TaxVision.PaymentApp.Api.Controllers;

/// <summary>
/// Cross-tenant por diseño (§42.6) — a diferencia de <see cref="SaaSPaymentsController"/> (que
/// resuelve el tenant del JWT), acá el tenant es un filtro OPCIONAL, no una restricción: sin
/// <c>tenantId</c> trae pagos de todos los tenants. Gateado por permisos
/// <c>platform.billing.*</c>, no por pertenencia a un tenant.
/// </summary>
[ApiController]
[Route("payments-app/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PaymentAppAdminController(IMessageBus bus) : ControllerBase
{
    public sealed record SetOnboardingPaymentMethodAvailabilityRequest(
        bool Enabled,
        string? DisabledReason = null,
        string? Reason = null
    );

    [HttpGet("onboarding/payment-methods")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<OnboardingPaymentMethodAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOnboardingPaymentMethods(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<OnboardingPaymentMethodAdminResponse>>>(
            new GetOnboardingPaymentMethodsAdminQuery(),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    [HttpPut("onboarding/payment-methods/{provider}/{method}/availability")]
    [HasPermission(PlatformPermissions.BillingPaymentMethodsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.g.admin_manage")]
    [ProducesResponseType<OnboardingPaymentMethodAdminResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetOnboardingPaymentMethodAvailability(
        PaymentProviderCode provider,
        PaymentMethodKind method,
        SetOnboardingPaymentMethodAvailabilityRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OnboardingPaymentMethodAdminResponse>>(
            new SetOnboardingPaymentMethodAvailabilityCommand(
                provider,
                method,
                request.Enabled,
                request.DisabledReason,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp(),
                Reason: request.Reason
            ),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    public sealed record ConfigurePlatformPaymentProviderRequest(
        Dictionary<string, string?>? Values,
        bool ConfirmLive = false,
        string? Reason = null
    );

    /// <summary>Proveedores con los que cobra la plataforma. Nunca devuelve un secreto, solo sus últimos 4.</summary>
    [HttpGet("providers")]
    [HasPermission(PlatformPermissions.BillingProvidersManage)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<PlatformPaymentProviderAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPlatformPaymentProviders(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PlatformPaymentProviderAdminResponse>>>(
            new ListPlatformPaymentProvidersQuery(),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Guarda credenciales. Un campo vacío conserva el actual; se prueban con el proveedor antes de guardar.</summary>
    [HttpPut("providers/{provider}")]
    [HasPermission(PlatformPermissions.BillingProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.g.admin_manage")]
    [ProducesResponseType<PlatformPaymentProviderAdminResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ConfigurePlatformPaymentProvider(
        PaymentProviderCode provider,
        ConfigurePlatformPaymentProviderRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PlatformPaymentProviderAdminResponse>>(
            new ConfigurePlatformPaymentProviderCommand(
                provider,
                request.Values ?? [],
                request.ConfirmLive,
                request.Reason,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Prueba las credenciales en uso con una consulta de solo lectura: nunca cobra.</summary>
    [HttpPost("providers/{provider}/test")]
    [HasPermission(PlatformPermissions.BillingProvidersManage)]
    [RateLimit("payment_app.g.admin_manage")]
    [ProducesResponseType<PlatformProviderConnectionCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TestPlatformPaymentProvider(PaymentProviderCode provider, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformProviderConnectionCheck>>(
            new TestPlatformPaymentProviderCommand(provider, HttpContext.GetPlatformOperatorStamp()),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    [HttpGet("payments")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<PagedResult<SaaSPaymentAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> SearchAllTenants(
        [FromQuery] PaymentStatus? status,
        [FromQuery] SaaSPaymentType? type,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct,
        [FromQuery] SaaSPaymentDateField dateField = SaaSPaymentDateField.Created
    ) => Search(tenantId: null, status, type, from, to, page, pageSize, dateField, ct);

    [HttpGet("tenants/{tenantId:guid}/payments")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<PagedResult<SaaSPaymentAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> SearchForTenant(
        Guid tenantId,
        [FromQuery] PaymentStatus? status,
        [FromQuery] SaaSPaymentType? type,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct,
        [FromQuery] SaaSPaymentDateField dateField = SaaSPaymentDateField.Created
    ) => Search(tenantId, status, type, from, to, page, pageSize, dateField, ct);

    /// <summary>Cobrado bruto, reembolsado y neto por mes y/o tipo (NEW-PAY-07). Rango máximo 366 días.</summary>
    [HttpGet("revenue")]
    [HasPermission(PlatformPermissions.BillingRevenueRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<CollectedRevenueDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCollectedRevenue(
        [FromQuery] DateTime fromUtc,
        [FromQuery] DateTime toUtc,
        [FromQuery] string? groupBy,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<CollectedRevenueDto>>(
            new GetCollectedRevenueQuery(fromUtc, toUtc, groupBy),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Conteo de cobros por estado en un rango (NEW-PAY-08).</summary>
    [HttpGet("payments/stats")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<SaaSPaymentStatsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPaymentStats(
        [FromQuery] DateTime fromUtc,
        [FromQuery] DateTime toUtc,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<SaaSPaymentStatsDto>>(
            new GetSaaSPaymentStatsQuery(fromUtc, toUtc),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Detalle de un cobro: líneas, intentos, reembolsos y estado legal (NEW-PAY-01).</summary>
    [HttpGet("payments/{id:guid}")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<SaaSPaymentAdminDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPayment(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<SaaSPaymentAdminDetailResponse>>(
            new GetSaaSPaymentAdminDetailQuery(id),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>URL firmada y corta del recibo PDF del cobro (NEW-PAY-02). Queda en la auditoría del operador.</summary>
    [HttpGet("payments/{id:guid}/receipt-url")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<ReceiptDownloadUrlResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReceiptUrl(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ReceiptDownloadUrlResponse>>(
            new GetSaaSPaymentReceiptUrlAdminQuery(id, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Auditoría propia del cobro, sin PII de pago en los payloads (NEW-PAY-10).</summary>
    [HttpGet("payments/{id:guid}/audit")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<PaymentAuditEntryAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPaymentAudit(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PaymentAuditEntryAdminResponse>>>(
            new ListPaymentAuditAdminQuery(id),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Métodos de pago guardados de una oficina, enmascarados (NEW-PAY-03).</summary>
    [HttpGet("tenants/{tenantId:guid}/payment-methods")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<SavedPaymentMethodAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTenantPaymentMethods(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<SavedPaymentMethodAdminResponse>>>(
            new ListTenantPaymentMethodsAdminQuery(tenantId),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    public sealed record OperatorActionRequest(string Reason, string? TicketId);

    public sealed record SetLegalHoldRequest(bool Enabled, string Reason, string? TicketId);

    /// <summary>Cancela un cobro pendiente que no llegó al proveedor (NEW-PAY-04).</summary>
    [HttpPost("payments/{id:guid}/cancel")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType<SaaSPaymentAdminDetailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelPayment(
        Guid id,
        OperatorActionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SaaSPaymentAdminDetailResponse>>(
            new CancelSaaSPaymentByOperatorCommand(
                id,
                request.Reason,
                request.TicketId,
                idempotencyKey ?? string.Empty,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Reintenta ahora un cobro fallido o pendiente, mismo monto y método por defecto (NEW-PAY-05).</summary>
    [HttpPost("payments/{id:guid}/retry")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType<SaaSPaymentAdminDetailResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RetryPayment(
        Guid id,
        OperatorActionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SaaSPaymentAdminDetailResponse>>(
            new RetrySaaSPaymentByOperatorCommand(
                id,
                request.Reason,
                request.TicketId,
                idempotencyKey ?? string.Empty,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Accepted(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Pone o quita la retención legal del cobro (NEW-PAY-06).</summary>
    [HttpPut("payments/{id:guid}/legal-hold")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType<SaaSPaymentAdminDetailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetLegalHold(Guid id, SetLegalHoldRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SaaSPaymentAdminDetailResponse>>(
            new SetSaaSPaymentLegalHoldCommand(
                id,
                request.Enabled,
                request.Reason,
                request.TicketId,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Webhooks fallidos, rechazados, viejos o en revisión, sin payload (NEW-PAY-11).</summary>
    [HttpGet("webhooks/failed")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<PagedResult<WebhookEventAdminResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListFailedWebhooks(
        [FromQuery] WebhookEventStatus[]? status,
        [FromQuery] PaymentProviderCode? provider,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<WebhookEventAdminResponse>>>(
            new ListFailedWebhooksAdminQuery(status, provider, fromUtc, toUtc, page, size),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Reprocesa un webhook fallido o rechazado con el payload guardado (verificado al recibirlo); no acepta
    /// cuerpo del proveedor. 200 con el estado resultante del evento.</summary>
    [HttpPost("webhooks/{id:guid}/reprocess")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType<WebhookReprocessAdminResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReprocessWebhook(
        Guid id,
        OperatorActionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<WebhookReprocessAdminResponse>>(
            new ReprocessWebhookEventByOperatorCommand(
                id,
                request.Reason,
                request.TicketId,
                idempotencyKey ?? string.Empty,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Reenvía <c>OnboardingPaymentSucceededIntegrationEvent</c>/<c>Failed</c> para un
    /// pago de onboarding ya en estado terminal cuyo evento nunca llegó a Auth (p.ej. resuelto
    /// por <c>PendingChargeReconciliationJob</c> antes de que ese job publicara el evento -- ver
    /// <see cref="RepublishOnboardingPaymentResultHandler"/>). No re-ejecuta ningún cobro, solo
    /// reenvía la notificación downstream.</summary>
    [HttpPost("payments/{id:guid}/republish-onboarding-result")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RateLimit("payment_app.g.admin_manage")]
    public async Task<IActionResult> RepublishOnboardingResult(Guid id, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new RepublishOnboardingPaymentResultCommand(id, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    public sealed record RefundRequest(long RefundAmountCents, string Reason);

    private const int MaxIdempotencyKeyLength = 64;

    /// <summary>Reembolso de soporte. Nunca self-service: un tenant no se reembolsa su propia suscripción.</summary>
    [HttpPost("payments/{id:guid}/refund")]
    [HasPermission(PlatformPermissions.BillingRefundsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Refund(
        Guid id,
        RefundRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        // La clave viaja al proveedor (PayPal-Request-Id admite hasta 108 caracteres).
        if (idempotencyKey is { Length: > MaxIdempotencyKeyLength })
            return BadRequest(
                new Error(
                    "SaaSPayment.InvalidIdempotencyKey",
                    $"Idempotency-Key must be at most {MaxIdempotencyKeyLength} characters."
                )
            );

        var result = await bus.InvokeAsync<Result>(
            new RefundSaaSPaymentCommand(
                id,
                request.RefundAmountCents,
                request.Reason,
                userId,
                idempotencyKey,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    public sealed record ResolveReviewRequest(string Resolution, string? Note);

    /// <summary>Pagos con un éxito del proveedor que no se aplicó (pago cerrado o monto distinto). Solo lectura.</summary>
    [HttpGet("payments/review")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<SaaSPaymentReviewResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListForReview([FromQuery] bool resolved, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<SaaSPaymentReviewResponse>>>(
            new ListSaaSPaymentsForReviewQuery(resolved),
            ct
        );
        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Registra la decisión tomada a mano (Refunded | BenefitApplied | NoActionNeeded). Nunca
    /// reembolsa ni aplica beneficios.</summary>
    [HttpPost("payments/{id:guid}/review/resolve")]
    [HasPermission(PlatformPermissions.BillingPaymentsManage)]
    [RateLimit("payment_app.m.refund")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResolveReview(Guid id, ResolveReviewRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ResolveSaaSPaymentReviewCommand(
                id,
                request.Resolution,
                request.Note,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }

    /// <summary>Mismos filtros que <see cref="SearchAllTenants"/> — un solo request, sin
    /// paginación (capado a <see cref="SearchSaaSPaymentsAdminHandler.MaxExportRows"/>; para volúmenes mayores el reporte
    /// debería moverse a un job async, fuera de scope de J.3).</summary>
    [HttpGet("payments/export")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [RateLimit("payment_app.h.admin_export")]
    [Produces("text/csv")]
    public async Task<IActionResult> ExportCsv(
        [FromQuery] Guid? tenantId,
        [FromQuery] PaymentStatus? status,
        [FromQuery] SaaSPaymentType? type,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<SaaSPaymentAdminResponse>>>(
            new SearchSaaSPaymentsAdminQuery(
                tenantId,
                status,
                type,
                from,
                to,
                Page: 1,
                PageSize: SearchSaaSPaymentsAdminHandler.MaxExportRows,
                Operator: HttpContext.GetPlatformOperatorStamp(),
                IsExport: true
            ),
            ct
        );

        if (result.IsFailure)
            return StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);

        // BB-17 — WriteWithBom: sin BOM, Excel abre el CSV con la codepage ANSI y los acentos de los
        // nombres de clientes salen como mojibake. Encoding.UTF8.GetBytes() NO emite BOM.
        var csv = CsvWriter.WriteWithBom(
            [
                "Id",
                "TenantId",
                "Status",
                "Type",
                "AmountCents",
                "Currency",
                "ProviderCode",
                "ExternalChargeReference",
                "FailureCode",
                "PaidAtUtc",
                "CreatedAtUtc",
            ],
            result.Value.Items.Select(p =>
                (IReadOnlyList<string?>)
                    [
                        p.Id.ToString(),
                        p.TenantId.ToString(),
                        p.Status,
                        p.Type,
                        p.AmountCents.ToString(),
                        p.Currency,
                        p.ProviderCode,
                        p.ExternalChargeReference,
                        p.FailureCode,
                        p.PaidAtUtc?.ToString("O"),
                        p.CreatedAtUtc.ToString("O"),
                    ]
            )
        );

        return File(csv, "text/csv", $"saas-payments-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
    }

    private async Task<IActionResult> Search(
        Guid? tenantId,
        PaymentStatus? status,
        SaaSPaymentType? type,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize,
        SaaSPaymentDateField dateField,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<SaaSPaymentAdminResponse>>>(
            new SearchSaaSPaymentsAdminQuery(
                tenantId,
                status,
                type,
                from,
                to,
                page <= 0 ? 1 : page,
                pageSize <= 0 ? 50 : pageSize,
                DateField: dateField
            ),
            ct
        );

        return result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(result.Error.ToPaymentAppHttpStatusCode(), result.Error);
    }
}
