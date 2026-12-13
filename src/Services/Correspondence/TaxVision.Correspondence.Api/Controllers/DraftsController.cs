using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.ResourceAuthorization;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.Correspondence.Api.Requests;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Application.Compose;
using TaxVision.Correspondence.Application.Trash;
using TaxVision.Correspondence.Domain.Compose;
using Wolverine;

namespace TaxVision.Correspondence.Api.Controllers;

/// <summary>
/// Fase 11 — CRUD de <c>Draft</c> (crear, leer, autoguardar, descartar). Fase 12 agrega
/// <c>/drafts/{id}/attachments/...</c> — referencias a archivos ya subidos a CloudStorage, nunca
/// bytes. Fase 14 agrega <c>/drafts/{id}/send</c> — llamada síncrona y bloqueante a Postmaster, el
/// cierre de la cadena completa (plan §0/§14). <c>POST /correspondence/messages/{id}/reply/draft</c>
/// vive en <see cref="MessagesController"/> en cambio, junto a <c>/body</c>/<c>/attachments</c>:
/// aunque devuelve forma de draft, la URL cuelga del recurso "mensaje" (mismo criterio que
/// <see cref="ThreadsController"/> ya documenta para <c>GET /messages/{id}</c>). TenantId siempre
/// del JWT, nunca de la ruta/body.
/// </summary>
[ApiController]
[Route("correspondence/drafts")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
// SP-36: el operador no entra a los datos de la oficina.
[DenyPlatformAdmin]
public sealed class DraftsController(
    IMessageBus bus,
    IDraftRepository drafts,
    IAuthorizationService authorizationService,
    IOptionsMonitor<ResourceOwnershipOptions> ownershipOptions,
    ICorrelationContext correlation,
    IMailboxVisibilityResolver visibility,
    ICustomerAccessResolver customerAccess
) : ControllerBase
{
    private const int DefaultSize = 20;

    private static readonly Error CustomerScopeRequired = new(
        "Correspondence.CustomerScopeRequired",
        "Pass exactly one of customerId, unlinked=true or scope=all."
    );

    /// <summary>
    /// RBAC Fase 4 (RBAC_Hardening_Plan.md) — chequeo de ownership tras flag, compartido por
    /// AutoSave/Discard/AttachFile/RemoveAttachment/Send. Sin permiso "manage" de override para
    /// Draft (a diferencia de ShareLink/SignatureRequest): el plan no lo pidió para Correspondence,
    /// así que solo el creador (o PlatformAdmin) puede operar sobre un draft ajeno una vez
    /// activado. Los drafts previos a esta fase tienen <see cref="Draft.CreatedByUserId"/> en
    /// <see cref="Guid.Empty"/> (backfill imposible — no hay fuente de verdad histórica) y por lo
    /// tanto quedan fuera del alcance de cualquier no-PlatformAdmin mientras el flag esté prendido.
    /// </summary>
    private async Task<IActionResult?> CheckOwnershipAsync(
        Guid tenantId,
        Guid draftId,
        Microsoft.AspNetCore.Authorization.Infrastructure.OperationAuthorizationRequirement operation,
        CancellationToken ct
    )
    {
        if (!ownershipOptions.CurrentValue.Enabled)
            return null;

        var existing = await drafts.GetByIdAsync(tenantId, draftId, ct);
        if (existing is null)
            return null;

        var authorized = await authorizationService.AuthorizeAsync(User, existing, operation);
        return authorized.Succeeded
            ? null
            : StatusCode(
                StatusCodes.Status403Forbidden,
                new Error("Draft.NotOwner", "Only the draft's creator can perform this action.")
            );
    }

    /// <summary>
    /// Fase 15 — "retomar un autoguardado": drafts abiertos (<c>Status=Draft</c>) del customer,
    /// más reciente primero. Lean por diseño (<see cref="DraftListItem"/>) — para el composer
    /// completo de UNO, ver <see cref="GetById"/>.
    /// </summary>
    // ---------- GET /correspondence/offboarding-impact/{userId} ----------
    // Pre-flight (punto 3.2): cuántos borradores abiertos hay que reasignar antes de retirar a este empleado.
    [HttpGet("/correspondence/offboarding-impact/{userId:guid}")]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [HasPermission(UserManagementPermissions.UsersManage)]
    [RateLimit("correspondence.f.draft_read")]
    [ProducesResponseType<OffboardingImpactResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OffboardingImpact(Guid userId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<OffboardingImpactResponse>(new OffboardingImpactQuery(tenantId, userId), ct);
        return Ok(result);
    }

    [HttpGet]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.f.draft_read")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? customerId,
        [FromQuery] bool unlinked,
        [FromQuery(Name = "scope")] string? scopeName,
        [FromQuery] string? q,
        [FromQuery] bool hasAttachments,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] int page,
        [FromQuery] int size,
        CancellationToken ct
    )
    {
        if (!TryResolveCustomerScope(customerId, unlinked, scopeName, out var scope))
            return BadRequest(CustomerScopeRequired);
        if (!MailListParams.TryDateRange(fromUtc, toUtc, out var from, out var to))
            return BadRequest(MailListParams.InvalidDateRange);
        var filter = MailListParams.Filter(q, hasAttachments, from, to);
        scope = scope.RestrictedTo(await customerAccess.ResolveRestrictedUserIdAsync(User, ct));

        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        // A1 — el listado de borradores mostraba los de TODOS los usuarios del tenant. Mismo criterio
        // que la lectura de uno: el propio, salvo que vea el buzón de la oficina.
        var canSeeOthers = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct) is null;
        var result = await bus.InvokeAsync<PagedResult<DraftListItem>>(
            new ListDraftsQuery(
                tenantId,
                scope,
                NormalizePage(page),
                NormalizeSize(size),
                canSeeOthers ? null : userId,
                filter
            ),
            ct
        );
        return Ok(result);
    }

    /// <summary>
    /// Carpeta "Sent" del cliente final: mensajes ya enviados de un customer, más reciente primero.
    /// Ruta propia (<c>/correspondence/sent</c>) porque semánticamente NO es un draft abierto, aunque
    /// comparta el aggregate <c>Draft</c>. Lean — el body se pide con <see cref="GetById"/> al abrir.
    /// </summary>
    [HttpGet("/correspondence/sent")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.draft_read")]
    public async Task<IActionResult> ListSent(
        [FromQuery] Guid? customerId,
        [FromQuery] bool unlinked,
        [FromQuery(Name = "scope")] string? scopeName,
        [FromQuery] string? q,
        [FromQuery] bool hasAttachments,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] int page,
        [FromQuery] int size,
        CancellationToken ct
    )
    {
        if (!TryResolveCustomerScope(customerId, unlinked, scopeName, out var scope))
            return BadRequest(CustomerScopeRequired);
        if (!MailListParams.TryDateRange(fromUtc, toUtc, out var from, out var to))
            return BadRequest(MailListParams.InvalidDateRange);
        var filter = MailListParams.Filter(q, hasAttachments, from, to);
        scope = scope.RestrictedTo(await customerAccess.ResolveRestrictedUserIdAsync(User, ct));

        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<PagedResult<SentMessageListItem>>(
            new ListSentMessagesQuery(tenantId, scope, NormalizePage(page), NormalizeSize(size), visible, filter),
            ct
        );
        return Ok(result);
    }

    // Papelera unificada (entrantes + enviados borrados) de un customer.
    [HttpGet("/correspondence/trash")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.draft_read")]
    public async Task<IActionResult> ListTrash(
        [FromQuery] Guid? customerId,
        [FromQuery] bool unlinked,
        [FromQuery(Name = "scope")] string? scopeName,
        [FromQuery] string? q,
        [FromQuery] bool hasAttachments,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] int page,
        [FromQuery] int size,
        CancellationToken ct
    )
    {
        if (!TryResolveCustomerScope(customerId, unlinked, scopeName, out var scope))
            return BadRequest(CustomerScopeRequired);
        if (!MailListParams.TryDateRange(fromUtc, toUtc, out var from, out var to))
            return BadRequest(MailListParams.InvalidDateRange);
        var filter = MailListParams.Filter(q, hasAttachments, from, to);
        scope = scope.RestrictedTo(await customerAccess.ResolveRestrictedUserIdAsync(User, ct));

        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<PagedResult<TrashItem>>(
            new ListTrashQuery(tenantId, scope, NormalizePage(page), NormalizeSize(size), visible, filter),
            ct
        );
        return Ok(result);
    }

    // Enviado a la papelera / restaurar / borrar permanente.
    [HttpPost("/correspondence/sent/{id:guid}/trash")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> TrashSent(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result>(new TrashSentMessageCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("/correspondence/sent/{id:guid}/restore")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> RestoreSent(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result>(new RestoreSentMessageCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("/correspondence/sent/{id:guid}")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> PurgeSent(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result>(new PurgeSentMessageCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> Create([FromBody] CreateDraftBody body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        // A1 — de qué buzón se redacta: el AccountId venía del cuerpo y nadie lo validaba.
        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var restrictTo = await customerAccess.ResolveRestrictedUserIdAsync(User, ct);
        var result = await bus.InvokeAsync<Result<Guid>>(
            new CreateDraftCommand(tenantId, body.CustomerId, body.AccountId, userId, visible, restrictTo),
            ct
        );
        return result.IsSuccess
            ? Ok(new { draftId = result.Value })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.f.draft_read")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        // A1 — un borrador es un correo a medio escribir. Lo lee su autor; el resto solo si ve el buzón
        // de la oficina, que es la misma señal (visible == null) que ya gobierna la lectura del correo.
        var canReadOthers = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct) is null;
        var result = await bus.InvokeAsync<Result<DraftDetail>>(
            new GetDraftQuery(tenantId, id, userId, canReadOthers),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>204, sin body — mismo criterio que no hay precedente PATCH previo en este servicio, así que se elige la convención más estándar para un PATCH que no tiene nada útil que devolver.</summary>
    [HttpPatch("{id:guid}")]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> AutoSave(Guid id, [FromBody] AutoSaveDraftBody body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(ToCommand(tenantId, id, body), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> Discard(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Delete, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new DiscardDraftCommand(tenantId, id), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>204, sin body — mismo criterio que <see cref="AutoSave"/>.</summary>
    [HttpPost("{id:guid}/attachments")]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> AttachFile(Guid id, [FromBody] AttachFileToDraftBody body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var command = new AttachFileToDraftCommand(
            tenantId,
            id,
            body.FileId,
            body.Filename,
            body.ContentType,
            body.SizeBytes
        );
        var result = await bus.InvokeAsync<Result>(command, ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("{id:guid}/attachments/{fileId:guid}")]
    [HasPermission(CorrespondencePermissions.Compose)]
    [RateLimit("correspondence.g.draft_manage")]
    public async Task<IActionResult> RemoveAttachment(Guid id, Guid fileId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Update, ct);
        if (forbidden is not null)
            return forbidden;

        var result = await bus.InvokeAsync<Result>(new RemoveDraftAttachmentCommand(tenantId, id, fileId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Fase 14 — llama a Postmaster de forma síncrona y bloqueante; esta request HTTP no responde
    /// hasta tener el resultado real del envío (plan §0/§14). Permiso separado de
    /// <see cref="CorrespondencePermissions.Compose"/> (plan §27): redactar es reversible, enviar
    /// no lo es.
    /// </summary>
    [HttpPost("{id:guid}/send")]
    [HasPermission(CorrespondencePermissions.Send)]
    [RateLimit("correspondence.l.draft_send")]
    public async Task<IActionResult> Send(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var forbidden = await CheckOwnershipAsync(tenantId, id, Operations.Send, ct);
        if (forbidden is not null)
            return forbidden;

        // CN-02: el buzón se vuelve a mirar al enviar.
        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<SendDraftResult>>(
            new SendDraftCommand(tenantId, id, userId, correlation.CorrelationId, visible),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
        // COR-17: Postmaster todavía está enviando; el borrador queda en Sending.
        if (result.Value.InProgress)
            return Accepted(new { sentMessageId = result.Value.SentMessageId, inProgress = true });
        return Ok(
            new { sentMessageId = result.Value.SentMessageId, providerMessageId = result.Value.ProviderMessageId }
        );
    }

    private static AutoSaveDraftCommand ToCommand(Guid tenantId, Guid draftId, AutoSaveDraftBody body) =>
        new(
            tenantId,
            draftId,
            body.Subject,
            body.HtmlBody,
            body.TextBody,
            ToRecipients(body.To),
            ToRecipients(body.Cc),
            ToRecipients(body.Bcc)
        );

    private static IReadOnlyList<AutoSaveDraftRecipientInput>? ToRecipients(IReadOnlyList<DraftRecipientBody>? body) =>
        body?.Select(r => new AutoSaveDraftRecipientInput(r.Address, r.DisplayName)).ToList();

    // Mismo criterio que ThreadsController: defaults/clamping finales viven en el repositorio,
    // acá solo se evita mandar page/size negativo o cero explícito desde un query string ausente.
    private static int NormalizePage(int page) => page < 1 ? 1 : page;

    private static int NormalizeSize(int size) => size < 1 ? DefaultSize : size;

    /// <summary>
    /// Los listados de borradores, enviados y papelera piden el alcance explícito: el correo de un
    /// cliente (<c>customerId</c>) o el que no se archivó en ninguno (<c>unlinked=true</c>). Sin
    /// ninguno de los dos, 400: un <c>customerId</c> olvidado no debe leerse como "sin cliente".
    /// </summary>
    // Exactamente uno: customerId, unlinked=true o scope=all (todas las carpetas sin elegir cliente).
    private static bool TryResolveCustomerScope(
        Guid? customerId,
        bool unlinked,
        string? scopeName,
        out DraftCustomerScope scope
    )
    {
        scope = DraftCustomerScope.Unlinked;
        if (!string.IsNullOrWhiteSpace(scopeName))
        {
            if (
                !string.Equals(scopeName, "all", StringComparison.OrdinalIgnoreCase)
                || unlinked
                || customerId is not null
            )
                return false;
            scope = DraftCustomerScope.All;
            return true;
        }
        if (unlinked)
            return customerId is null;

        if (customerId is not { } id || id == Guid.Empty)
            return false;

        scope = DraftCustomerScope.ForCustomer(id);
        return true;
    }
}
