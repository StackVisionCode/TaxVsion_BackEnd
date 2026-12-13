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
using TaxVision.Calendar.Application.Appointments.Exports;
using Wolverine;

namespace TaxVision.Calendar.Api.Controllers;

/// <summary>
/// CP-08 (D-45): el TenantAdmin baja en un ZIP todas las citas de su oficina (citas, invitados y cambios de series). Sirve con
/// la oficina activa, bloqueada o cerrada (token de solo exportación). El operador no exporta.
/// </summary>
[ApiController]
[Route("calendar/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class CalendarExportsController(IMessageBus bus) : ControllerBase
{
    // ---------- POST /calendar/exports/appointments ----------
    [HttpPost("appointments")]
    [ClosedTenantExportRoute]
    [HasPermission(CalendarPermissions.Read)]
    [RateLimit("calendar.i.office_export")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Appointments(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OfficeDataExport>>(
            new ExportOfficeAppointmentsQuery(tenantId, userId, HttpContext.TraceIdentifier),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        Response.Headers.CacheControl = "no-store";
        var file = OfficeDataExportFile.Write(result.Value, DateTime.UtcNow);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
