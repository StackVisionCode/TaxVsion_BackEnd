using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.PaymentClient.Api.Common;
using TaxVision.PaymentClient.Application.Admin.Commands.RepublishTenantPaymentSucceeded;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.TenantPayments;
using Wolverine;

namespace TaxVision.PaymentClient.Api.Controllers;

/// <summary>
/// Cross-tenant por diseño (§42.6) — a diferencia de <see cref="TenantPaymentsController"/>
/// (que resuelve el tenant del JWT), acá el tenant es un filtro OPCIONAL: sin
/// <c>tenantId</c> trae pagos de todos los tenants. Gateado por permisos
/// <c>platform.*</c> (lectura y reproceso), no por pertenencia a un tenant.
/// </summary>
[ApiController]
[Route("payments-client/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PaymentClientAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("payments")]
    [RateLimit("payment_client.f.admin_read")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [ProducesResponseType<PagedResult<TenantPaymentAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> SearchAllTenants(
        [FromQuery] PaymentStatus? status,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct
    ) => Search(tenantId: null, status, from, to, page, pageSize, ct);

    [HttpGet("tenants/{tenantId:guid}/payments")]
    [RateLimit("payment_client.f.admin_read")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [ProducesResponseType<PagedResult<TenantPaymentAdminResponse>>(StatusCodes.Status200OK)]
    public Task<IActionResult> SearchForTenant(
        Guid tenantId,
        [FromQuery] PaymentStatus? status,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct
    ) => Search(tenantId, status, from, to, page, pageSize, ct);

    /// <summary>Mismos filtros que <see cref="SearchAllTenants"/> — un solo request, sin
    /// paginación (capado a <see cref="SearchTenantPaymentsAdminHandler.MaxExportRows"/>; para volúmenes mayores el reporte
    /// debería moverse a un job async, fuera de scope de J.3).</summary>
    [HttpGet("payments/export")]
    [RateLimit("payment_client.h.admin_export")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [Produces("text/csv")]
    public async Task<IActionResult> ExportCsv(
        [FromQuery] Guid? tenantId,
        [FromQuery] PaymentStatus? status,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<TenantPaymentAdminResponse>>>(
            new SearchTenantPaymentsAdminQuery(
                tenantId,
                status,
                from,
                to,
                Page: 1,
                PageSize: SearchTenantPaymentsAdminHandler.MaxExportRows,
                Operator: HttpContext.GetPlatformOperatorStamp(),
                IsExport: true
            ),
            ct
        );

        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        // BB-17 — WriteWithBom: sin BOM, Excel abre el CSV con la codepage ANSI y los acentos de los
        // nombres de clientes salen como mojibake. Encoding.UTF8.GetBytes() NO emite BOM.
        var csv = CsvWriter.WriteWithBom(
            [
                "Id",
                "TenantId",
                "Status",
                "AmountCents",
                "Currency",
                "PurposeKind",
                "ProviderCode",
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
                        p.AmountCents.ToString(),
                        p.Currency,
                        p.PurposeKind,
                        p.ProviderCode,
                        p.FailureCode,
                        p.PaidAtUtc?.ToString("O"),
                        p.CreatedAtUtc.ToString("O"),
                    ]
            )
        );

        return File(csv, "text/csv", $"tenant-payments-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
    }

    /// <summary>Éxitos del proveedor que no se aplicaron (pago cerrado o monto distinto). Solo lectura:
    /// el dueño decide cada caso (reembolso o pago manual en Billing).</summary>
    [HttpGet("webhooks/needs-review")]
    [RateLimit("payment_client.f.admin_read")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [ProducesResponseType<IReadOnlyList<WebhookNeedingReviewResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListWebhooksNeedingReview(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<WebhookNeedingReviewResponse>>>(
            new ListWebhooksNeedingReviewQuery(),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Proveedores de pago que cada oficina conectó en el CRM, y las que no tienen ninguno. Solo lectura, sin claves.</summary>
    [HttpGet("providers")]
    [RateLimit("payment_client.f.admin_read")]
    [HasPermission(PlatformPermissions.BillingRead)]
    [ProducesResponseType<PagedResult<OfficePaymentProvidersResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListOfficeProviders(
        [FromQuery] Guid? tenantId,
        [FromQuery] OfficePaymentSetup? setup,
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<OfficePaymentProvidersResponse>>>(
            new ListOfficePaymentProvidersQuery(tenantId, setup, page, pageSize <= 0 ? 50 : pageSize),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>GMV oficina → cliente y fee de plataforma por mes (NEW-PCL-02). Rango máximo 366 días.</summary>
    [HttpGet("stats")]
    [RateLimit("payment_client.f.admin_read")]
    [HasPermission(PlatformPermissions.BillingRevenueRead)]
    [ProducesResponseType<ClientPaymentsStatsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStats(
        [FromQuery] DateTime fromUtc,
        [FromQuery] DateTime toUtc,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<ClientPaymentsStatsDto>>(
            new GetClientPaymentsStatsQuery(fromUtc, toUtc),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record RepublishTenantPaymentSucceededRequest(
        IReadOnlyList<Guid> TenantPaymentIds,
        bool DryRun = true,
        string? Reason = null
    );

    /// <summary>Reposición de la señal "pagado" (PCL-2). Simula por defecto; con <c>dryRun=false</c>
    /// publica con motivo (10–500) y deja auditado quién la ejecutó. La misma <c>Idempotency-Key</c> no la repite.</summary>
    [HttpPost("payments/republish-succeeded-signal")]
    [RateLimit("payment_client.h.admin_export")]
    [HasPermission(PlatformPermissions.PaymentsClientReprocess)]
    [RequireRecentAuthentication(Minutes = 10)]
    [ProducesResponseType<RepublishTenantPaymentSucceededResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RepublishSucceededSignal(
        RepublishTenantPaymentSucceededRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RepublishTenantPaymentSucceededResponse>>(
            new RepublishTenantPaymentSucceededCommand(
                request.TenantPaymentIds ?? [],
                userId,
                request.DryRun,
                request.Reason,
                idempotencyKey,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private async Task<IActionResult> Search(
        Guid? tenantId,
        PaymentStatus? status,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<TenantPaymentAdminResponse>>>(
            new SearchTenantPaymentsAdminQuery(
                tenantId,
                status,
                from,
                to,
                page <= 0 ? 1 : page,
                pageSize <= 0 ? 50 : pageSize,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
