using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Shared;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// Apps de Google y Microsoft con las que las oficinas conectan sus buzones. Solo Owner y Administrator de la
/// plataforma. Nunca devuelve un secreto, solo sus últimos 4. Cambiar de app no desconecta ningún buzón.
/// </summary>
[ApiController]
[Route("connectors/platform/mail-apps")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.ConnectorsProvidersManage)]
public sealed class MailProviderAppsController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<MailProviderAppsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MailProviderAppsResponse>(new GetMailProviderAppsQuery(), ct));

    /// <summary>Un valor vacío conserva el guardado. Otro client id retira la app anterior y exige confirmarlo.</summary>
    public sealed record SaveMailProviderAppRequest(
        Dictionary<string, string?>? Values,
        string? Reason,
        bool AppChangeConfirmed = false
    );

    /// <summary>Guarda la app. Se prueba con el proveedor antes de guardar.</summary>
    [HttpPut("{provider}")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("connectors.g.accounts_manage")]
    [ProducesResponseType<MailProviderAppsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Save(string provider, SaveMailProviderAppRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<MailProviderAppsResponse>>(
                new SaveMailProviderAppCommand(
                    ProviderOf(provider),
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

    /// <summary>Prueba la app en uso. No conecta ni lee ningún buzón.</summary>
    [HttpPost("{provider}/test")]
    [RateLimit("connectors.g.accounts_manage")]
    [ProducesResponseType<MailProviderConnectionCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(string provider, CancellationToken ct) =>
        Respond(
            await bus.InvokeAsync<Result<MailProviderConnectionCheck>>(
                new TestMailProviderAppCommand(ProviderOf(provider), HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );

    public sealed record RemoveRetiredMailAppRequest(string? Reason);

    /// <summary>Borra una app reemplazada que ya no atiende ningún buzón.</summary>
    [HttpPost("retired/{appId:guid}/remove")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("connectors.g.accounts_manage")]
    [ProducesResponseType<MailProviderAppsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveRetired(
        Guid appId,
        RemoveRetiredMailAppRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        return Respond(
            await bus.InvokeAsync<Result<MailProviderAppsResponse>>(
                new RemoveRetiredMailAppCommand(
                    appId,
                    request.Reason,
                    actorUserId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    // IMAP y lo desconocido los rechaza el dominio: no conectan con una app.
    private static ProviderCode ProviderOf(string provider) =>
        Enum.TryParse<ProviderCode>(provider, ignoreCase: true, out var code) && Enum.IsDefined(code)
            ? code
            : ProviderCode.Imap;

    private IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "MailProviderApp.NotSupported" or "MailProviderApp.NotFound" => StatusCodes.Status404NotFound,
            "MailProviderApp.ActorRequired" => StatusCodes.Status403Forbidden,
            "MailProviderApp.ConfirmationRequired" or "MailProviderApp.StillInUse" or "MailProviderApp.IsCurrent" =>
                StatusCodes.Status409Conflict,
            "MailProviderApp.CredentialsRejected" => StatusCodes.Status422UnprocessableEntity,
            "MailProviderApp.Unreachable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
