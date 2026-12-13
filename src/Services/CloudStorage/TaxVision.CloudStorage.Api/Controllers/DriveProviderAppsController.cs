using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Application.Platform.Providers;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Apps de Google Drive, OneDrive y Dropbox con las que las oficinas conectan su almacenamiento. Solo Owner y
/// Administrator de la plataforma. Nunca devuelve un secreto, solo sus últimos 4. Cambiar de app no desconecta nada.
/// </summary>
[ApiController]
[Route("storage/admin/drive-apps")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.StorageProvidersManage)]
public sealed class DriveProviderAppsController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<DriveProviderAppsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<DriveProviderAppsResponse>(new GetDriveProviderAppsQuery(), ct));

    /// <summary>Un valor vacío conserva el guardado. Otro client id retira la app anterior y exige confirmarlo.</summary>
    public sealed record SaveDriveProviderAppRequest(
        Dictionary<string, string?>? Values,
        string? Reason,
        bool AppChangeConfirmed = false
    );

    /// <summary>Guarda la app. Se prueba con el proveedor antes de guardar.</summary>
    [HttpPut("{provider}")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType<DriveProviderAppsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Save(string provider, SaveDriveProviderAppRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<DriveProviderAppsResponse>>(
                new SaveDriveProviderAppCommand(
                    provider.ToLowerInvariant(),
                    request.Values ?? [],
                    request.Reason,
                    request.AppChangeConfirmed,
                    actorUserId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    /// <summary>Prueba la app en uso. No conecta ni lee ningún drive.</summary>
    [HttpPost("{provider}/test")]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType<DriveProviderConnectionCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(string provider, CancellationToken ct) =>
        Respond(
            await bus.InvokeAsync<Result<DriveProviderConnectionCheck>>(
                new TestDriveProviderAppCommand(provider.ToLowerInvariant(), HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );

    public sealed record RemoveRetiredDriveAppRequest(string? Reason);

    /// <summary>Borra una app reemplazada que ya no atiende ningún drive.</summary>
    [HttpPost("retired/{appId:guid}/remove")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType<DriveProviderAppsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveRetired(
        Guid appId,
        RemoveRetiredDriveAppRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<DriveProviderAppsResponse>>(
                new RemoveRetiredDriveAppCommand(
                    appId,
                    request.Reason,
                    actorUserId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    private IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "DriveProviderApp.NotSupported" or "DriveProviderApp.NotFound" => StatusCodes.Status404NotFound,
            "DriveProviderApp.ActorRequired" => StatusCodes.Status403Forbidden,
            "DriveProviderApp.ConfirmationRequired" or "DriveProviderApp.StillInUse" or "DriveProviderApp.IsCurrent" =>
                StatusCodes.Status409Conflict,
            "DriveProviderApp.CredentialsRejected" => StatusCodes.Status422UnprocessableEntity,
            "DriveProviderApp.Unreachable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
