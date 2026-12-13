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
using TaxVision.FinancialInsights.Application.Imports.Exports;
using Wolverine;

namespace TaxVision.FinancialInsights.Api.Controllers;

/// <summary>
/// CP-08 (D-45): el TenantAdmin baja en un CSV los movimientos financieros de todos los clientes de su oficina. Sirve con
/// la oficina activa, bloqueada o cerrada (token de solo exportación). El operador no exporta.
/// </summary>
[ApiController]
[Route("financial/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class FinancialExportsController(IMessageBus bus) : ControllerBase
{
    // ---------- POST /financial/exports/movements ----------
    [HttpPost("movements")]
    [ClosedTenantExportRoute]
    [HasPermission(FinancialInsightsPermissions.View)]
    [RateLimit("financial.i.office_export")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Movements(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeDataExport>>(
            new ExportOfficeMovementsQuery(tenantId, userId, HttpContext.TraceIdentifier),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var file = OfficeDataExportFile.Write(result.Value, DateTime.UtcNow);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
