using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tasks.Api.Filters;
using TaxVision.Tasks.ClientForms.Application.Settings;
using Wolverine;

namespace TaxVision.Tasks.Api.Controllers.ClientForms;

/// <summary>D-54 (SP-34): vencimiento y tope que recibe un enlace de captación si la oficina no los elige.</summary>
[ApiController]
[ClientFormsEndpoint]
[Route("tasks/forms/platform/intake-link-defaults")]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(TasksPermissions.FormsPlatformManage)]
[SkipClientFormsAccess]
public sealed class FormIntakeLinkDefaultsController(IMessageBus bus, TimeProvider clock) : ControllerBase
{
    public sealed record SetIntakeLinkDefaultsRequest(int LifetimeDays, int MaxSubmissions);

    [HttpGet]
    [RateLimit("task.f.form_read")]
    [ProducesResponseType<IntakeLinkDefaultsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IntakeLinkDefaultsResponse>(new GetIntakeLinkDefaultsQuery(), ct));

    [HttpPut]
    [RateLimit("task.h.form_templates_write")]
    [ProducesResponseType<IntakeLinkDefaultsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Set(SetIntakeLinkDefaultsRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Forbid();
        var result = await bus.InvokeAsync<Result<IntakeLinkDefaultsResponse>>(
            new SetIntakeLinkDefaultsCommand(
                userId,
                request.LifetimeDays,
                request.MaxSubmissions,
                clock.GetUtcNow().UtcDateTime,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
