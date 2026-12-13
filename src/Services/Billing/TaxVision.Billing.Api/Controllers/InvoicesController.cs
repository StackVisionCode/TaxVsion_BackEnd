using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Billing.Api.Authorization;
using TaxVision.Billing.Application.Invoices.ChangeInvoiceStatus;
using TaxVision.Billing.Application.Invoices.CreateInvoiceDraft;
using TaxVision.Billing.Application.Invoices.DeleteInvoice;
using TaxVision.Billing.Application.Invoices.EditInvoice;
using TaxVision.Billing.Application.Invoices.GetInvoice;
using TaxVision.Billing.Application.Invoices.GetInvoiceDetail;
using TaxVision.Billing.Application.Invoices.GetInvoicesDashboardSummary;
using TaxVision.Billing.Application.Invoices.GetInvoicesSummary;
using TaxVision.Billing.Application.Invoices.IssueInvoice;
using TaxVision.Billing.Application.Invoices.ListInvoices;
using TaxVision.Billing.Application.Invoices.OverrideInvoiceStatus;
using TaxVision.Billing.Application.Invoices.RecordManualPayment;
using TaxVision.Billing.Application.Invoices.ReissueInvoice;
using TaxVision.Billing.Application.Invoices.RetryInvoicePdf;
using TaxVision.Billing.Application.Invoices.SendInvoiceToCustomer;
using TaxVision.Billing.Application.Invoices.VoidInvoice;
using TaxVision.Billing.Application.Payments.ListUnappliedPayments;
using TaxVision.Billing.Application.Payments.ResolveUnappliedPayment;
using Wolverine;

namespace TaxVision.Billing.Api.Controllers;

/// <summary>
/// Facturación tenant→cliente. El tenant y el actor salen siempre del JWT validado, nunca del payload.
/// Fase 1: crear borrador → emitir (genera el PDF vía Documents) → leer.
/// </summary>
[ApiController]
[Route("billing/invoices")]
[Authorize]
// Los mismos actores que declara el catálogo de Auth para invoicing.* (Permission.InferAllowedActorTypes).
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
// SP-36: el operador no entra a los datos de la oficina.
[DenyPlatformAdmin]
public sealed class InvoicesController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    public sealed record CreateInvoiceDraftRequest(
        InvoiceCustomerInput Customer,
        string Currency,
        IReadOnlyList<InvoiceLineInput> Lines,
        string? Notes,
        InvoiceIssuerInput? Issuer
    );

    [HttpPost]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<CreateInvoiceDraftResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateDraft(CreateInvoiceDraftRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CreateInvoiceDraftResult>>(
            new CreateInvoiceDraftCommand(
                tenantId,
                actorId,
                request.Customer,
                request.Currency,
                request.Lines,
                request.Notes,
                request.Issuer
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{invoiceId:guid}/issue")]
    [RateLimit("billing.g.invoice_issue")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<IssueInvoiceResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Issue(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<IssueInvoiceResult>>(
            new IssueInvoiceCommand(tenantId, invoiceId, actorId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Manda la factura emitida al cliente por correo. El cuerpo lo arma Notification con la plantilla
    /// <c>billing.invoice_sent</c> de Scribe (cáscara y logo de la oficina); acá solo se publica el evento.
    /// </summary>
    [HttpPost("{invoiceId:guid}/send")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Send(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new SendInvoiceToCustomerCommand(tenantId, invoiceId, actorId, canViewAll),
            ct
        );

        return result.IsSuccess ? Accepted() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Vuelve a pedir el PDF de una factura cuyo PDF falló (PdfStatus = Failed).</summary>
    [HttpPost("{invoiceId:guid}/pdf/retry")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RetryPdf(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result>(
            new RetryInvoicePdfCommand(tenantId, invoiceId, actorId, canViewAll),
            ct
        );

        return result.IsSuccess ? Accepted() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.View)]
    [ProducesResponseType<IReadOnlyList<InvoiceSummaryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] int take,
        [FromQuery] Guid? customerId,
        [FromQuery] string? status,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        // Bypass admin: customers.view_all (PlatformAdmin/TenantAdmin/supervisor) ve todas las facturas.
        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        // status=open|past-due (aging del dashboard); otro valor se ignora.
        var result = await bus.InvokeAsync<Result<IReadOnlyList<InvoiceSummaryResponse>>>(
            new ListInvoicesQuery(tenantId, userId, canViewAll, take, customerId, InvoiceListStatuses.Parse(status)),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Totales de facturación de la oficina (las tarjetas de cabecera): cobrado, por cobrar, tiempo medio de cobro y
    /// borradores, sobre TODAS las facturas visibles para el actor. Exige invoicing.summary.view (lo delega el owner).
    /// </summary>
    [HttpGet("summary")]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.SummaryView)]
    [ProducesResponseType<InvoicesSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<InvoicesSummaryResponse>>(
            new GetInvoicesSummaryQuery(tenantId, userId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Revenue e Invoice aging del dashboard, sumados en SQL: cobrado por mes y por día de la oficina, facturado, tasa
    /// de cobro en 6 meses y pendiente por días vencida. Mismo permiso que las tarjetas de Billing.
    /// </summary>
    [HttpGet("dashboard-summary")]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.SummaryView)]
    [ProducesResponseType<InvoicesDashboardSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DashboardSummary(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<InvoicesDashboardSummaryResponse>>(
            new GetInvoicesDashboardSummaryQuery(tenantId, userId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record RecordManualPaymentRequest(string Method, long? AmountCents, DateTime? PaidAtUtc);

    /// <summary>Registra un pago manual/offline (efectivo, cheque, transferencia…) — marca la factura Paid.</summary>
    [HttpPost("{invoiceId:guid}/record-payment")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<RecordManualPaymentResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RecordManualPayment(
        Guid invoiceId,
        RecordManualPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<RecordManualPaymentResult>>(
            new RecordManualPaymentCommand(
                tenantId,
                invoiceId,
                request.Method,
                request.AmountCents,
                request.PaidAtUtc,
                actorId,
                canViewAll,
                idempotencyKey
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{invoiceId:guid}")]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.View)]
    [ProducesResponseType<InvoiceSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<InvoiceSummaryResponse>>(
            new GetInvoiceQuery(tenantId, invoiceId, userId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Lectura rica (cliente + líneas) para prellenar la edición.</summary>
    [HttpGet("{invoiceId:guid}/detail")]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.View)]
    [ProducesResponseType<InvoiceDetailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDetail(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<InvoiceDetailResponse>>(
            new GetInvoiceDetailQuery(tenantId, invoiceId, userId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record EditInvoiceRequest(
        InvoiceCustomerInput Customer,
        string Currency,
        IReadOnlyList<InvoiceLineInput> Lines,
        string? Notes
    );

    /// <summary>Edita una factura editable (borrador, o emitida/enviada sin pagos). Recalcula totales y,
    /// si estaba emitida, reconcilia el stock (bloquea si falta), refresca el cobro y regenera el PDF.</summary>
    [HttpPut("{invoiceId:guid}")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<EditInvoiceResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Edit(Guid invoiceId, EditInvoiceRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<EditInvoiceResult>>(
            new EditInvoiceCommand(
                tenantId,
                invoiceId,
                actorId,
                request.Customer,
                request.Currency,
                request.Lines,
                request.Notes,
                canViewAll
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Borra (soft) un BORRADOR. Emitida/pagada no se borra: usar <c>/void</c>.</summary>
    [HttpDelete("{invoiceId:guid}")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid invoiceId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new DeleteInvoiceCommand(tenantId, invoiceId, actorId, canViewAll),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ChangeInvoiceStatusRequest(string ToStatus, string? Reason);

    /// <summary>Cambio de estado MANUAL (item 6.2): solo transiciones legales de la matriz del dominio
    /// (hoy Issued⇄Sent). Emitir/cobrar/anular usan sus endpoints dedicados. Cada cambio se audita.</summary>
    [HttpPost("{invoiceId:guid}/status")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<ChangeInvoiceStatusResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeStatus(
        Guid invoiceId,
        ChangeInvoiceStatusRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<ChangeInvoiceStatusResult>>(
            new ChangeInvoiceStatusCommand(tenantId, invoiceId, request.ToStatus, request.Reason, actorId, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record OverrideInvoiceStatusRequest(string ToStatus, string? Reason);

    /// <summary>
    /// CORRECCIÓN de estado a gusto de la oficina: cualquier estado → Draft/Issued/Sent/Paid/Voided, con motivo
    /// obligatorio y rastro de auditoría. Volver a "sin cobrar" revierte los pagos (los cobros online hay que
    /// reembolsarlos en el proveedor: la respuesta los lista). Exige invoicing.status.override.
    /// </summary>
    [HttpPost("{invoiceId:guid}/status/override")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.StatusOverride)]
    [ProducesResponseType<OverrideInvoiceStatusResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OverrideStatus(
        Guid invoiceId,
        OverrideInvoiceStatusRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<OverrideInvoiceStatusResult>>(
            new OverrideInvoiceStatusCommand(
                tenantId,
                invoiceId,
                request.ToStatus,
                request.Reason,
                actorId,
                canViewAll
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record VoidInvoiceRequest(string? Reason);

    /// <summary>Anula una factura emitida/pagada y repone el stock descontado al emitir.</summary>
    [HttpPost("{invoiceId:guid}/void")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    // F3-04 (PW-14, D-35): anular es solo del administrador de la oficina; el pago manual sigue en el empleado.
    [AllowActorTypes(ActorType.TenantAdmin)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Void(Guid invoiceId, VoidInvoiceRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result>(
            new VoidInvoiceCommand(tenantId, invoiceId, actorId, request.Reason, canViewAll),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ReissueInvoiceRequest(string? Reason);

    /// <summary>Reemisión enlazada (item 6.3): anula esta factura y crea un BORRADOR de reemplazo enlazado
    /// (copia de cliente/líneas), arrastrando el pago ya cobrado como crédito. Devuelve el id del reemplazo
    /// para abrirlo en el editor y corregirlo antes de emitir.</summary>
    [HttpPost("{invoiceId:guid}/reissue")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    // Anula la original: solo el administrador de la oficina, igual que /void.
    [AllowActorTypes(ActorType.TenantAdmin)]
    [ProducesResponseType<ReissueInvoiceResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reissue(Guid invoiceId, ReissueInvoiceRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var canViewAll = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<ReissueInvoiceResult>>(
            new ReissueInvoiceCommand(tenantId, invoiceId, actorId, request.Reason, canViewAll),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Cobros confirmados que no se pudieron aplicar (factura anulada, desconocida, otra moneda).</summary>
    [HttpGet("unapplied-payments")]
    [RateLimit("billing.f.invoice_read")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType<IReadOnlyList<UnappliedPaymentResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListUnappliedPayments(
        [FromQuery] bool includeResolved,
        [FromQuery] int take,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<UnappliedPaymentResponse>>>(
            new ListUnappliedPaymentsQuery(tenantId, includeResolved, take),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record ResolveUnappliedPaymentRequest(string Resolution, string? Note);

    /// <summary>Marca el cobro como resuelto (Refunded | AppliedAsCredit) con una nota. No mueve dinero.</summary>
    [HttpPost("unapplied-payments/{unappliedPaymentId:guid}/resolve")]
    [RateLimit("billing.g.invoice_manage")]
    [HasPermission(InvoicingPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResolveUnappliedPayment(
        Guid unappliedPaymentId,
        ResolveUnappliedPaymentRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ResolveUnappliedPaymentCommand(tenantId, unappliedPaymentId, request.Resolution, request.Note, actorId),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
