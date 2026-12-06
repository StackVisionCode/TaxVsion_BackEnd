using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Correspondence.Api.Requests;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Application.Compose;
using TaxVision.Correspondence.Application.Messages;
using Wolverine;

namespace TaxVision.Correspondence.Api.Controllers;

/// <summary>
/// Primer endpoint HTTP de Correspondence alcanzable por un usuario final real (empleado del
/// tenant viendo su inbox) — no M2M. TenantId siempre del JWT, nunca de la ruta/query.
/// </summary>
[ApiController]
[Route("correspondence/messages")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class MessagesController(
    IMessageBus bus,
    IMailboxVisibilityResolver visibility,
    ICustomerAccessResolver customerAccess,
    ICorrelationContext correlation
) : ControllerBase
{
    /// <summary>
    /// Marca este correo inbound como leído (estado compartido por el tenant). Idempotente — abrir el
    /// cuerpo ya lo marca leído solo, esto es la acción explícita del menú del mensaje.
    /// </summary>
    [HttpPost("{id:guid}/read")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.message_read")]
    public Task<IActionResult> MarkRead(Guid id, CancellationToken ct) => SetReadState(id, isRead: true, ct);

    /// <summary>Marca este correo inbound como NO leído (estado compartido por el tenant). Idempotente.</summary>
    [HttpPost("{id:guid}/unread")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.message_read")]
    public Task<IActionResult> MarkUnread(Guid id, CancellationToken ct) => SetReadState(id, isRead: false, ct);

    // A la papelera (soft-delete).
    [HttpPost("{id:guid}/trash")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.thread_manage")]
    public async Task<IActionResult> Trash(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var (visible, restrictTo, actor) = await ResolveActionScopeAsync(tenantId, ct);
        var result = await bus.InvokeAsync<Result>(
            new TrashIncomingMessageCommand(tenantId, id, visible, restrictTo, actor, correlation.CorrelationId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Restaurar desde la papelera.
    [HttpPost("{id:guid}/restore")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.thread_manage")]
    public async Task<IActionResult> Restore(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var (visible, restrictTo, actor) = await ResolveActionScopeAsync(tenantId, ct);
        var result = await bus.InvokeAsync<Result>(
            new RestoreIncomingMessageCommand(tenantId, id, visible, restrictTo, actor, correlation.CorrelationId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Borrado permanente (solo desde la papelera).
    [HttpDelete("{id:guid}")]
    [HasPermission(CorrespondencePermissions.Manage)]
    [RateLimit("correspondence.g.thread_manage")]
    public async Task<IActionResult> Purge(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var (visible, restrictTo, _) = await ResolveActionScopeAsync(tenantId, ct);
        var result = await bus.InvokeAsync<Result>(
            new PurgeIncomingMessageCommand(tenantId, id, visible, restrictTo),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private async Task<IActionResult> SetReadState(Guid id, bool isRead, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var (visible, restrictTo, actor) = await ResolveActionScopeAsync(tenantId, ct);
        var result = await bus.InvokeAsync<Result>(
            new SetMessageReadStateCommand(tenantId, id, isRead, visible, restrictTo, actor, correlation.CorrelationId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Gate de las acciones sobre un mensaje (buzón y cliente asignado) y quién actúa, para el aviso en vivo.</summary>
    private async Task<(IReadOnlyCollection<Guid>? Visible, Guid? RestrictTo, Guid? Actor)> ResolveActionScopeAsync(
        Guid tenantId,
        CancellationToken ct
    )
    {
        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var restrictTo = await customerAccess.ResolveRestrictedUserIdAsync(User, ct);
        return (visible, restrictTo, User.TryGetUserId(out var userId) ? userId : null);
    }

    /// <summary>Fase 9 — metadata de UN mensaje, mismo DTO que el listado paginado del hilo. Nunca llama a Connectors (a diferencia de <see cref="GetBody"/>).</summary>
    [HttpGet("{id:guid}")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.message_read")]
    public async Task<IActionResult> GetMetadata(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<MessageSummary>>(
            new GetMessageMetadataQuery(tenantId, id, visible),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}/body")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.message_read")]
    public async Task<IActionResult> GetBody(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<MessageBodyResult>>(
            new GetMessageBodyQuery(
                tenantId,
                id,
                visible,
                User.TryGetUserId(out var userId) ? userId : null,
                correlation.CorrelationId
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("{id:guid}/attachments")]
    [HasPermission(CorrespondencePermissions.Read)]
    [RateLimit("correspondence.f.message_read")]
    public async Task<IActionResult> GetAttachments(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<IReadOnlyList<AttachmentSummary>>>(
            new ListMessageAttachmentsQuery(
                tenantId,
                id,
                visible,
                await customerAccess.ResolveRestrictedUserIdAsync(User, ct)
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fase 8 — dispara la descarga bajo demanda. Idempotente: si ya está Downloaded, devuelve el CloudStorageFileId cacheado sin volver a pedirle nada a Connectors.</summary>
    [HttpPost("{id:guid}/attachments/{attachmentId:guid}/download")]
    [HasPermission(CorrespondencePermissions.AttachmentDownload)]
    [ClosedTenantExportRoute]
    [RateLimit("correspondence.i.attachment_download")]
    public async Task<IActionResult> DownloadAttachment(Guid id, Guid attachmentId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<DownloadAttachmentResult>>(
            new DownloadAttachmentCommand(tenantId, id, attachmentId, userId, visible),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Fase 8 — URL presignada de un attachment ya descargado. 409 si no se pidió o sigue en curso;
    /// 400 con mensaje seguro si la descarga falló, nunca el motivo crudo (ver <c>GetAttachmentDownloadUrlHandler</c>).
    /// </summary>
    [HttpGet("{id:guid}/attachments/{attachmentId:guid}/download-url")]
    [HasPermission(CorrespondencePermissions.AttachmentDownload)]
    [ClosedTenantExportRoute]
    [RateLimit("correspondence.f.message_read")]
    public async Task<IActionResult> GetAttachmentDownloadUrl(Guid id, Guid attachmentId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<AttachmentDownloadUrlResult>>(
            new GetAttachmentDownloadUrlQuery(tenantId, id, attachmentId, visible),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Fase 10/11 — arranca (o reutiliza) un reply sobre este mensaje. Vive acá y no en
    /// <see cref="DraftsController"/> porque la URL cuelga del recurso "mensaje", mismo criterio
    /// que <c>/body</c>/<c>/attachments</c> de arriba — aunque el resultado tenga forma de draft.
    /// Devuelve <c>{ draftId, subject, replyContext }</c> tal cual lo arma
    /// <see cref="StartReplyResult"/> (Fase 10) para pre-poblar el composer del frontend.
    ///
    /// <para>
    /// Fase A1 — cerrado lo que la Fase 4 de RBAC había dejado fuera de alcance. Sigue sin chequeo de
    /// resource ownership sobre un draft identificado (es get-or-create: no hay id todavía), pero ahora
    /// <c>StartReplyHandler</c> reutiliza solo el borrador PROPIO y valida el buzón de envío. Antes
    /// reutilizaba el reply abierto de cualquier colega sobre el mismo hilo: el segundo en responder
    /// terminaba editando —y enviando— el texto a medio escribir del primero.
    /// </para>
    /// </summary>
    [HttpPost("{id:guid}/reply/draft")]
    [HasPermission(CorrespondencePermissions.Reply)]
    [RateLimit("correspondence.g.reply_start")]
    public async Task<IActionResult> StartReplyDraft(Guid id, [FromBody] StartReplyBody body, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var visible = await visibility.ResolveVisibleAccountIdsAsync(User, tenantId, ct);
        var result = await bus.InvokeAsync<Result<StartReplyResult>>(
            new StartReplyCommand(tenantId, id, body.AccountId, userId, visible),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
