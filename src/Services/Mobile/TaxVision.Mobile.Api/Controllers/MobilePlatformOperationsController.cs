using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Mobile.Application.Platform;
using Wolverine;

namespace TaxVision.Mobile.Api.Controllers;

/// <summary>
/// V2-F8-L12: operación de Mobile para plataforma, solo metadatos (sin coordenadas, clientes ni fotos). Bajo /mobile:
/// el Gateway solo enruta ese prefijo.
/// </summary>
[ApiController]
[Authorize]
[Route("mobile/platform/operations")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MobilePlatformOperationsController(IMessageBus bus) : ControllerBase
{
    [HttpGet("staff-mileage-access")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<PagedResult<StaffMileageAccessAdminItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> StaffMileageAccess(
        [FromQuery] Guid? tenantId,
        [FromQuery] string? action,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = MobilePlatformPaging.DefaultPageSize,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<StaffMileageAccessAdminItem>>>(
            new ListStaffMileageAccessQuery(tenantId, action, ToUtc(from), ToUtc(to), page, pageSize),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error.Code == "StaffMileageAccess.InvalidRange"
            ? BadRequest(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("vehicle-photo-sweep")]
    [HasPermission(PlatformPermissions.SystemHealthRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<VehiclePhotoSweepStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> VehiclePhotoSweep(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<VehiclePhotoSweepStatusResponse>(new GetVehiclePhotoSweepStatusQuery(), ct));

    private static DateTime? ToUtc(DateTime? value) =>
        value is { } v
            ? (v.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : v.ToUniversalTime())
            : null;
}
