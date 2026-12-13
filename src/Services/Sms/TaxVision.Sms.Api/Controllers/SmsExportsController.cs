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
using TaxVision.Sms.Application.Messages.Exports;
using Wolverine;

namespace TaxVision.Sms.Api.Controllers;

/// <summary>
/// CP-08 (D-45): el TenantAdmin baja en un ZIP todos los SMS de su oficina y su lista de bajas. Sirve con
/// la oficina activa, bloqueada o cerrada (token de solo exportación). El operador no exporta.
/// </summary>
[ApiController]
[Route("sms/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class SmsExportsController(IMessageBus bus) : ControllerBase
{
    // ---------- POST /sms/exports/messages ----------
    [HttpPost("messages")]
    [ClosedTenantExportRoute]
    [HasPermission(SmsPermissions.Read)]
    [RateLimit("sms.i.office_export")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Messages(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeDataExport>>(
            new ExportOfficeSmsQuery(tenantId, userId, HttpContext.TraceIdentifier),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var file = OfficeDataExportFile.Write(result.Value, DateTime.UtcNow);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
