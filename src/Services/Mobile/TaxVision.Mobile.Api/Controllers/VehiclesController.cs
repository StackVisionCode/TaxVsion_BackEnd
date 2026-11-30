using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Mobile.Api.Requests;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Application.Vehicles.Queries;
using Wolverine;

namespace TaxVision.Mobile.Api.Controllers;

[ApiController]
[Authorize]
[AllowActorTypes(ActorType.CustomerPortal)]
[AllowApplications(AccessApplication.ClientMobile)]
[Route("mobile/vehicles")]
[Produces("application/json")]
public sealed class VehiclesController(IMessageBus bus, MobileAppAccessGate gate) : ControllerBase
{
    [HttpPost]
    [HasPermission(MobilePermissions.VehiclesManage)]
    [RateLimit("mobile.g.vehicle_write")]
    [ProducesResponseType<VehicleResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(VehicleInput request, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanManageVehiclesAsync(tenant, ct)) is { } denied)
            return denied;
        var result = await bus.InvokeAsync<Result<VehicleResponse>>(
            new CreateVehicleCommand(tenant, customer, request),
            ct
        );
        return Respond(result, v => CreatedAtAction(nameof(GetById), new { id = v.Id }, v));
    }

    [HttpGet("{id:guid}")]
    [HasPermission(MobilePermissions.VehiclesRead)]
    [RateLimit("mobile.f.vehicle_read")]
    [ProducesResponseType<VehicleResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanReadAsync(tenant, ct)) is { } denied)
            return denied;
        return Respond(
            await bus.InvokeAsync<Result<VehicleResponse>>(new GetVehicleQuery(tenant, customer, id), ct),
            Ok
        );
    }

    [HttpGet]
    [HasPermission(MobilePermissions.VehiclesRead)]
    [RateLimit("mobile.f.vehicle_read")]
    [ProducesResponseType<PagedResult<VehicleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int size = 50)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanReadAsync(tenant, ct)) is { } denied)
            return denied;
        return Respond(
            await bus.InvokeAsync<Result<PagedResult<VehicleResponse>>>(
                new ListVehiclesQuery(tenant, customer, page, size),
                ct
            ),
            Ok
        );
    }

    [HttpPut("{id:guid}")]
    [HasPermission(MobilePermissions.VehiclesManage)]
    [RateLimit("mobile.g.vehicle_write")]
    [ProducesResponseType<VehicleResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, VehicleInput request, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanManageVehiclesAsync(tenant, ct)) is { } denied)
            return denied;
        return Respond(
            await bus.InvokeAsync<Result<VehicleResponse>>(new UpdateVehicleCommand(tenant, customer, id, request), ct),
            Ok
        );
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(MobilePermissions.VehiclesManage)]
    [RateLimit("mobile.g.vehicle_write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanManageVehiclesAsync(tenant, ct)) is { } denied)
            return denied;
        var result = await bus.InvokeAsync<Result>(new DeleteVehicleCommand(tenant, customer, id), ct);
        return result.IsSuccess ? NoContent() : Error(result.Error);
    }

    // Foto del vehículo: 202 "processing"; la nueva se ve cuando el antivirus la aprueba (GET del vehículo).
    [HttpPost("{id:guid}/photo")]
    [HasPermission(MobilePermissions.VehiclesManage)]
    [RateLimit("mobile.g.vehicle_photo_write")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(VehiclePhotoUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = VehiclePhotoUpload.MaxRequestBytes)]
    [ProducesResponseType<UploadVehiclePhotoResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> UploadPhoto(Guid id, IFormFile? file, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer, out var user))
            return Unauthorized();
        if (await Denied(gate.CanManageVehiclesAsync(tenant, ct)) is { } denied)
            return denied;
        var content = await VehiclePhotoUpload.ReadAsync(file, ct);
        if (content.IsFailure)
            return Error(content.Error);
        var result = await bus.InvokeAsync<Result<UploadVehiclePhotoResponse>>(
            new UploadVehiclePhotoCommand(tenant, customer, user, id, content.Value),
            ct
        );
        return result.IsSuccess ? Accepted(result.Value) : Error(result.Error);
    }

    [HttpGet("{id:guid}/photo")]
    [HasPermission(MobilePermissions.VehiclesRead)]
    [RateLimit("mobile.f.vehicle_read")]
    [ProducesResponseType<VehiclePhotoUrlResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPhoto(Guid id, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanReadAsync(tenant, ct)) is { } denied)
            return denied;
        return Respond(
            await bus.InvokeAsync<Result<VehiclePhotoUrlResponse>>(
                new GetVehiclePhotoUrlQuery(tenant, customer, id),
                ct
            ),
            Ok
        );
    }

    [HttpDelete("{id:guid}/photo")]
    [HasPermission(MobilePermissions.VehiclesManage)]
    [RateLimit("mobile.g.vehicle_write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemovePhoto(Guid id, CancellationToken ct)
    {
        if (!Identity(out var tenant, out var customer))
            return Unauthorized();
        if (await Denied(gate.CanManageVehiclesAsync(tenant, ct)) is { } denied)
            return denied;
        var result = await bus.InvokeAsync<Result>(new RemoveVehiclePhotoCommand(tenant, customer, id), ct);
        return result.IsSuccess ? NoContent() : Error(result.Error);
    }

    private bool Identity(out Guid tenantId, out Guid customerId) => Identity(out tenantId, out customerId, out _);

    private bool Identity(out Guid tenantId, out Guid customerId, out Guid userId)
    {
        Response.Headers.CacheControl = "no-store";
        customerId = Guid.Empty;
        return this.TryGetTenantAndUser(out tenantId, out userId)
            && User.TryGetCustomerId(out customerId)
            && customerId != Guid.Empty;
    }

    // Puerta de la app del cliente: derecho de la oficina y gracia.
    private async Task<IActionResult?> Denied(Task<Result> check)
    {
        var allowed = await check;
        return allowed.IsSuccess ? null : StatusCode(allowed.Error.ToHttpStatusCode(), allowed.Error);
    }

    private ObjectResult Error(Error error) => StatusCode(VehicleErrorStatus.Of(error), error);

    private IActionResult Respond<T>(Result<T> result, Func<T, IActionResult> success) =>
        result.IsSuccess ? success(result.Value) : Error(result.Error);
}
