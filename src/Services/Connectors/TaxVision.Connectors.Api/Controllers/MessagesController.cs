using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Connectors.Api.Requests;
using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Application.Providers;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// M2M interno — solo Correspondence (u otro microservicio backend), nunca un usuario final ni el
/// frontend (política "ServiceOnly", claim <c>actor_type=Service</c>). No debe exponerse en las
/// rutas públicas del Gateway. Body-fetch bajo demanda (Fase 8): nunca se llama desde el pipeline
/// de webhooks metadata-first (Fase 7).
/// <para>
/// El tenant del cuerpo tiene que ser el del token: los tokens de servicio se emiten por tenant,
/// así que un cuerpo con otro tenant es un cruce, nunca un caso legítimo.
/// </para>
/// </summary>
[ApiController]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
[Route("connectors/messages")]
public sealed class MessagesController(IMessageBus bus) : ControllerBase
{
    private const string ServiceOnlyExemptReason =
        "M2M interno — solo otro microservicio backend (Postmaster/Correspondence), nunca expuesto al "
        + "Gateway publico (ServiceOnly, actor_type=Service). Mismo criterio que "
        + "CorrespondenceMessagesController.Send de Postmaster (Fase 4.4).";

    [HttpPost("{providerMessageId}/body")]
    [RateLimitExempt(ServiceOnlyExemptReason)]
    public async Task<IActionResult> GetBody(
        string providerMessageId,
        [FromBody] GetMessageBodyRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryResolveTenantId(body.TenantId, out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<MessageBodyDto>>(
            new GetMessageBodyQuery(tenantId, body.AccountId, providerMessageId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{providerMessageId}/attachments/{attachmentId}")]
    [RateLimitExempt(ServiceOnlyExemptReason)]
    public async Task<IActionResult> GetAttachment(
        string providerMessageId,
        string attachmentId,
        [FromBody] GetMessageAttachmentRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryResolveTenantId(body.TenantId, out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<MessageAttachmentDownload>>(
            new GetMessageAttachmentQuery(
                tenantId,
                body.AccountId,
                providerMessageId,
                attachmentId,
                body.Filename,
                body.SizeBytes,
                body.PartId
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        var download = result.Value;
        return File(download.Content, download.ContentType, download.Filename);
    }

    /// <summary>D3 §3.7 — el token nunca sale de Connectors: el caller (Postmaster) manda un DTO normalizado, nunca ve el access token de Gmail/Graph.</summary>
    [HttpPost("~/connectors/accounts/{accountId:guid}/send")]
    [RateLimitExempt(
        ServiceOnlyExemptReason
            + " Ademas ya protegido por el limiter de dominio connectors.k.send (ISendRateLimiter/Redis, "
            + "D3 Fase 5) — capa completamente separada del HTTP [RateLimit] de esta fase."
    )]
    public async Task<IActionResult> Send(Guid accountId, [FromBody] SendMessageRequest body, CancellationToken ct)
    {
        if (!this.TryResolveTenantId(body.TenantId, out var tenantId))
            return Forbid();

        List<OutboundAttachment> attachments;
        List<OutboundInlineAsset> inlineAssets;
        try
        {
            attachments = (body.Attachments ?? [])
                .Select(a => new OutboundAttachment(
                    a.Filename,
                    a.ContentType,
                    Convert.FromBase64String(a.ContentBase64)
                ))
                .ToList();
            inlineAssets = (body.InlineAssets ?? [])
                .Select(a => new OutboundInlineAsset(
                    a.ContentId,
                    a.ContentType,
                    Convert.FromBase64String(a.ContentBase64)
                ))
                .ToList();
        }
        catch (FormatException)
        {
            return BadRequest(
                new Error(
                    "Connectors.InvalidAttachmentEncoding",
                    "One or more attachments have invalid base64 content."
                )
            );
        }

        var message = new OutboundMessage(
            body.Subject,
            body.Html,
            body.Text,
            body.To,
            body.Cc,
            body.Bcc,
            body.ReplyToDisplayAddress,
            body.InReplyToInternetMessageId,
            body.References,
            body.ReplyToProviderMessageId,
            attachments,
            inlineAssets,
            body.ClientMessageId
        );

        var result = await bus.InvokeAsync<Result<SendMessageResult>>(
            new SendMessageCommand(tenantId, accountId, message, body.IdempotencyKey, body.Automated),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>SCR-PC: ¿salió por el buzón este Message-ID? Para reconciliar un envío sin confirmar; solo lectura.</summary>
    [HttpPost("~/connectors/accounts/{accountId:guid}/messages/lookup")]
    [RateLimitExempt(ServiceOnlyExemptReason)]
    public async Task<IActionResult> Lookup(
        Guid accountId,
        [FromBody] LookupSentMessageRequest body,
        CancellationToken ct
    )
    {
        if (!this.TryResolveTenantId(body.TenantId, out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<SentMessageLookupResult>>(
            new LookupSentMessageQuery(tenantId, accountId, body.InternetMessageId),
            ct
        );
        return result.IsSuccess
            ? Ok(
                new
                {
                    outcome = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(result.Value.Outcome.ToString()),
                }
            )
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
