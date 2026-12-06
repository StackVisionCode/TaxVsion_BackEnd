using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Application.Operators.Queries;
using TaxVision.Auth.Application.Roles.Queries;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Roles de operador (V2-F1-L09) con permisos de plataforma. Siempre sobre la oficina de plataforma; el rol
/// Platform Owner es de sistema y no se edita aquí.
/// </summary>
[ApiController]
[Route("auth/platform/roles")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformRolesController(IMessageBus bus) : ControllerBase
{
    public sealed record PlatformRoleRequest(string Name, string? Description, IReadOnlyList<Guid> PermissionIds);

    public sealed record UpdatePlatformRoleRequest(
        string Name,
        string? Description,
        IReadOnlyList<Guid> PermissionIds,
        int ExpectedVersion
    );

    [HttpGet]
    [HasPermission(PlatformPermissions.RolesRead)]
    [RateLimit("auth.f.role_read")]
    [ProducesResponseType<IReadOnlyList<PlatformRoleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRoles(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<PlatformRoleResponse>>(new GetPlatformRolesQuery(), ct));

    [HttpGet("{roleId:guid}")]
    [HasPermission(PlatformPermissions.RolesRead)]
    [RateLimit("auth.f.role_read")]
    [ProducesResponseType<PlatformRoleResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRole(Guid roleId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformRoleResponse>>(new GetPlatformRoleQuery(roleId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpGet("permissions")]
    [HasPermission(PlatformPermissions.RolesRead)]
    [RateLimit("auth.f.role_read")]
    [ProducesResponseType<IReadOnlyList<PermissionResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPermissions(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<PermissionResponse>>(new GetPlatformPermissionsCatalogQuery(), ct));

    [HttpPost]
    [HasPermission(PlatformPermissions.RolesManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.role_manage")]
    [ProducesResponseType<PlatformRoleResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(PlatformRoleRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PlatformRoleResponse>>(
            new CreatePlatformRoleCommand(requesterId, request.Name, request.Description, request.PermissionIds),
            ct
        );
        return result.IsSuccess
            ? Created($"/auth/platform/roles/{result.Value.Id}", result.Value)
            : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpPut("{roleId:guid}")]
    [HasPermission(PlatformPermissions.RolesManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.role_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid roleId, UpdatePlatformRoleRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new UpdatePlatformRoleCommand(
                roleId,
                requesterId,
                request.Name,
                request.Description,
                request.PermissionIds,
                request.ExpectedVersion
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpPost("{roleId:guid}/deactivate")]
    [HasPermission(PlatformPermissions.RolesManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.role_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(Guid roleId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new DeactivatePlatformRoleCommand(roleId, requesterId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(StatusFor(result.Error), result.Error);
    }

    // Versión vieja → 409; el mapeo común de BuildingBlocks no se toca.
    private static int StatusFor(Error error) =>
        error.Code == PlatformRoleHandlers.VersionConflict.Code
            ? StatusCodes.Status409Conflict
            : error.ToHttpStatusCode();
}
