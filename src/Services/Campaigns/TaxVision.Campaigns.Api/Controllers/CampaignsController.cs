using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Api.Requests;
using TaxVision.Campaigns.Application.Campaigns;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Campaigns.Commands;
using TaxVision.Campaigns.Application.Campaigns.Queries;
using TaxVision.Campaigns.Application.ChannelControl;
using TaxVision.Campaigns.Application.ChannelControl.Queries;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Runs.Queries;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Application.Scheduling.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// Orquestador de campañas — staff únicamente (TenantEmployee/TenantAdmin/PlatformAdmin). TenantId/
/// UserId SIEMPRE del JWT (<c>this.TryGetTenantAndUser</c>), nunca del body. Permiso
/// <c>campaigns.manage</c> (ya cableado en Auth). Slice 1: crear/listar/ver Draft.
/// </summary>
[ApiController]
[Route("campaigns")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class CampaignsController(IMessageBus bus, IUserPermissionsSource permissions) : ControllerBase
{
    private const int DefaultSize = 20;

    /// <summary>Mapea el contenido por canal del body al input de Application (canal como string).</summary>
    private static IReadOnlyList<ChannelContentInput>? MapContents(IReadOnlyList<CampaignContentRequest>? contents) =>
        contents
            ?.Select(c => new ChannelContentInput(
                c.Channel.ToString(),
                c.Subject,
                c.Title,
                c.Body,
                c.InAppExpiresAfterDays,
                c.InAppAction
            ))
            .ToList();

    [HttpPost]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateCampaignRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(
            new CreateCampaignCommand(
                tenantId,
                userId,
                request.Name,
                request.ToChannelsFlag(),
                request.Message,
                request.Subject,
                MapContents(request.Contents),
                request.Purpose
            ),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { id = result.Value.Id }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.list")]
    [ProducesResponseType<PagedResult<CampaignResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] CampaignStatus? status,
        [FromQuery] int page,
        [FromQuery] int size,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<PagedResult<CampaignResponse>>(
            new ListCampaignsQuery(tenantId, status, NormalizePage(page), NormalizeSize(size)),
            ct
        );
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(new GetCampaignQuery(tenantId, id), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Edita una campaña en Draft (nombre/canales/contenido).</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, CreateCampaignRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(
            new UpdateCampaignCommand(
                tenantId,
                id,
                request.Name,
                request.ToChannelsFlag(),
                request.Message,
                request.Subject,
                MapContents(request.Contents),
                request.Purpose
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Canales que la oficina puede elegir hoy (Push apagado hasta habilitarlo).</summary>
    [HttpGet("channels/availability")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignChannelAvailabilityResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChannelAvailability(
        [FromServices] CampaignChannelAvailability channels,
        CancellationToken ct
    ) => Ok(await channels.DescribeAsync(ct));

    /// <summary>CMP-019: estado de Push e In-App de la oficina (restricciones de plataforma; la cuota llega después).</summary>
    [HttpGet("channels/status")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignChannelStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChannelStatus(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();
        return Ok(
            await bus.InvokeAsync<CampaignChannelStatusResponse>(new GetCampaignChannelStatusQuery(tenantId), ct)
        );
    }

    /// <summary>Elimina la campaña (los runs históricos quedan).</summary>
    [HttpDelete("{id:guid}")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new DeleteCampaignCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Draft → Ready.</summary>
    [HttpPost("{id:guid}/ready")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkReady(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(new MarkCampaignReadyCommand(tenantId, id), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Ready/Scheduled → Draft (para reeditar).</summary>
    [HttpPost("{id:guid}/revise")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Revise(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(
            new RevertCampaignToDraftCommand(tenantId, id),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Archiva la campaña.</summary>
    [HttpPost("{id:guid}/archive")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(new ArchiveCampaignCommand(tenantId, id), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Selecciona el remitente (SenderProfile) de la campaña para un canal (solo en Draft).</summary>
    [HttpPost("{id:guid}/senders")]
    [HasPermission(CampaignsPermissions.Manage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetSender(Guid id, SetCampaignSenderRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignResponse>>(
            new SetCampaignSenderCommand(tenantId, id, request.Channel, request.SenderProfileId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{id:guid}/send-now")]
    [HasPermission(CampaignsPermissions.Send)]
    [RateLimit("campaigns.g.send")]
    [ProducesResponseType<CampaignRunResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> SendNow(Guid id, SendNowRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var recipients = (request.Recipients ?? [])
            .Select(r => new StartRunRecipient(r.ContactRef, r.Email, r.PhoneE164))
            .ToList();

        // F4 — reenviamos el bearer de la sesión para autorizar el cobro en el Wallet (on-behalf-of).
        var result = await bus.InvokeAsync<Result<CampaignRunResponse>>(
            new StartCampaignRunCommand(tenantId, id, userId, recipients, ExtractBearerToken()),
            ct
        );
        return result.IsSuccess
            ? AcceptedAtAction(nameof(GetRun), new { runId = result.Value.Id }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Envío inmediato resolviendo la audiencia desde listas de contactos y/o entradas manuales (opt-out/dedupe aplicados).</summary>
    [HttpPost("{id:guid}/send-to-audience")]
    [HasPermission(CampaignsPermissions.Send)]
    [RateLimit("campaigns.g.send")]
    [ProducesResponseType<CampaignRunResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> SendToAudience(Guid id, SendToAudienceRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var manual = (request.Manual ?? []).Select(m => new ManualAudienceEntry(m.Email, m.PhoneE164)).ToList();

        var canViewAllCustomers = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);
        var result = await bus.InvokeAsync<Result<CampaignRunResponse>>(
            new StartCampaignRunFromAudienceCommand(
                tenantId,
                id,
                userId,
                request.ContactListIds ?? [],
                manual,
                IncludeCustomers: request.IncludeCustomers,
                CanViewAllCustomers: canViewAllCustomers,
                CallerBearerToken: ExtractBearerToken(),
                CustomerIds: request.CustomerIds
            ),
            ct
        );
        return result.IsSuccess
            ? AcceptedAtAction(nameof(GetRun), new { runId = result.Value.Id }, result.Value)
            : StatusCode(AudienceStatusCode(result.Error), result.Error);
    }

    /// <summary>
    /// Preview de audiencia para el <b>estimado de costo</b> antes de enviar (00_Plan §10.2): resuelve la
    /// audiencia (opt-out/dedupe) SIN iniciar un run y devuelve el conteo de unidades por canal. El front
    /// cotiza ese conteo en el Wallet. Solo lectura.
    /// </summary>
    [HttpPost("{id:guid}/preview-audience")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<AudiencePreviewResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewAudience(Guid id, SendToAudienceRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var manual = (request.Manual ?? []).Select(m => new ManualAudienceEntry(m.Email, m.PhoneE164)).ToList();
        var canViewAllCustomers = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        var result = await bus.InvokeAsync<Result<AudiencePreviewResponse>>(
            new PreviewAudienceQuery(
                tenantId,
                id,
                request.ContactListIds ?? [],
                manual,
                request.IncludeCustomers,
                canViewAllCustomers,
                userId,
                request.CustomerIds
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(AudienceStatusCode(result.Error), result.Error);
    }

    // CMP-06: el directorio de clientes no respondió completo → 503 transitorio (el front ofrece reintentar).
    private static int AudienceStatusCode(Error error) =>
        error == CampaignRunErrors.AudienceIncomplete
            ? StatusCodes.Status503ServiceUnavailable
            : error.ToHttpStatusCode();

    /// <summary>Agenda la campaña (una vez o recurrente). La audiencia se resuelve en cada disparo desde las listas.</summary>
    [HttpPost("{id:guid}/schedule")]
    [HasPermission(CampaignsPermissions.Send)]
    [RateLimit("campaigns.g.send")]
    [ProducesResponseType<CampaignScheduleResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Schedule(Guid id, ScheduleCampaignRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        // A1 — se congela quién agenda y qué clientes ve: el disparo corre con actor de sistema y, sin
        // esto, con la visibilidad abierta. Mismo permiso que la ruta interactiva de arriba.
        var canViewAllCustomers = await permissions.HasPermissionAsync(User, CustomersPermissions.ViewAll, ct);

        // Frecuencia: texto libre tolerante (case-insensitive); default Custom (usa IntervalMinutes).
        var frequency = Enum.TryParse<RecurrenceFrequency>(request.Frequency, ignoreCase: true, out var f)
            ? f
            : RecurrenceFrequency.Custom;

        var result = await bus.InvokeAsync<Result<CampaignScheduleResponse>>(
            new ScheduleCampaignCommand(
                tenantId,
                id,
                request.Recurring,
                request.RunAtUtc,
                request.IntervalMinutes,
                request.ContactListIds ?? [],
                request.IncludeCustomers,
                userId,
                canViewAllCustomers,
                request.CustomerIds,
                frequency,
                request.EndsAtUtc,
                request.MaxOccurrences
            ),
            ct
        );
        return result.IsSuccess
            ? CreatedAtAction(nameof(ListSchedules), new { id }, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}/schedules")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.list")]
    [ProducesResponseType<PagedResult<CampaignScheduleResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSchedules(
        Guid id,
        [FromQuery] int page,
        [FromQuery] int size,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<PagedResult<CampaignScheduleResponse>>(
            new ListCampaignSchedulesQuery(tenantId, id, NormalizePage(page), NormalizeSize(size)),
            ct
        );
        return Ok(result);
    }

    /// <summary>
    /// Pausa / reanuda / cancela un agendado. <paramref name="scheduleAction"/> ∈ {pause, resume, cancel}. Al
    /// reanudar uno cuyo ejecutor ya no puede enviar, pasa a dispararse en nombre de quien lo reanuda.
    /// </summary>
    [HttpPost("schedules/{scheduleId:guid}/{scheduleAction}")]
    [HasPermission(CampaignsPermissions.Send)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignScheduleResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetScheduleState(
        Guid scheduleId,
        [FromRoute] string scheduleAction,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        if (!Enum.TryParse<ScheduleAction>(scheduleAction, ignoreCase: true, out var parsed))
            return BadRequest(
                new { code = "Schedule.UnknownAction", message = "Action must be pause, resume or cancel." }
            );

        Result<CampaignScheduleResponse> result;
        try
        {
            result = await bus.InvokeAsync<Result<CampaignScheduleResponse>>(
                new SetScheduleStateCommand(tenantId, scheduleId, parsed, userId),
                ct
            );
        }
        catch (DbUpdateConcurrencyException)
        {
            // El agendado cambió mientras tanto (disparo del scheduler, otro usuario): RowVersion → 409.
            return Conflict(
                new
                {
                    code = "Persistence.ConcurrencyConflict",
                    message = "The schedule changed meanwhile. Reload and try again.",
                }
            );
        }
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // ---------- GET /campaigns/offboarding-impact/{userId} ----------
    // Pre-flight del retiro (mismo patrón que /customers/offboarding-impact): agendados que pasan al sucesor.
    [HttpGet("offboarding-impact/{userId:guid}")]
    [HasPermission(UserManagementPermissions.UsersManage)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignsOffboardingImpactResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OffboardingImpact(Guid userId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<CampaignsOffboardingImpactResponse>(
            new GetCampaignsOffboardingImpactQuery(tenantId, userId),
            ct
        );
        return Ok(result);
    }

    [HttpGet("{id:guid}/runs")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.list")]
    [ProducesResponseType<PagedResult<CampaignRunResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRuns(Guid id, [FromQuery] int page, [FromQuery] int size, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<PagedResult<CampaignRunResponse>>(
            new ListCampaignRunsQuery(tenantId, id, NormalizePage(page), NormalizeSize(size)),
            ct
        );
        return Ok(result);
    }

    // ---------- GET /campaigns/runs/recent?take=5 ----------
    // Widget del dashboard: últimos runs de la oficina sin destinatarios y el próximo disparo.
    [HttpGet("runs/recent")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.list")]
    [ProducesResponseType<RecentCampaignRunsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRecentRuns([FromQuery] int take, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<RecentCampaignRunsResponse>(
            new ListRecentCampaignRunsQuery(tenantId, take, DateTime.UtcNow),
            ct
        );
        return Ok(result);
    }

    [HttpGet("runs/{runId:guid}")]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignRunResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRun(Guid runId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignRunResponse>>(new GetCampaignRunQuery(tenantId, runId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>El bearer crudo de la petición actual, sin el prefijo "Bearer ". Null si no viene.</summary>
    private string? ExtractBearerToken()
    {
        var header = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header))
            return null;
        const string prefix = "Bearer ";
        return header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? header[prefix.Length..].Trim()
            : header.Trim();
    }

    private static int NormalizePage(int page) => page < 1 ? 1 : page;

    private static int NormalizeSize(int size) => size is < 1 or > 100 ? DefaultSize : size;
}
