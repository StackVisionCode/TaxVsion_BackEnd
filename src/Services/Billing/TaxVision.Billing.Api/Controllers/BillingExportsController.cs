using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Billing.Api.Authorization;
using TaxVision.Billing.Application.Invoices.ExportOfficeInvoices;
using Wolverine;

namespace TaxVision.Billing.Api.Controllers;

/// <summary>
/// CP-08 (D-45): el TenantAdmin baja en un ZIP todas las facturas de su oficina (facturas, líneas y pagos). Sirve con
/// la oficina activa, bloqueada o cerrada (token de solo exportación). El operador no exporta.
/// </summary>
[ApiController]
[Route("billing/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class BillingExportsController(IMessageBus bus) : ControllerBase
{
    // ---------- POST /billing/exports/invoices ----------
    [HttpPost("invoices")]
    [ClosedTenantExportRoute]
    [HasPermission(InvoicingPermissions.View)]
    [RateLimit("billing.i.office_export")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Invoices(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeDataExport>>(
            new ExportOfficeInvoicesQuery(tenantId, userId, HttpContext.TraceIdentifier),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var file = OfficeDataExportFile.Write(result.Value, DateTime.UtcNow);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
