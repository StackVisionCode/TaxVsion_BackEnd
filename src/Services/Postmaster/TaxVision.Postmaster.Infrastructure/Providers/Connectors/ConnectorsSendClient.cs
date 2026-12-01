using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.ValueObjects;
using TaxVision.Postmaster.Infrastructure.Providers.Assets;

namespace TaxVision.Postmaster.Infrastructure.Providers.Connectors;

/// <summary>
/// Implementación de <see cref="IConnectedMailboxSender"/> vía el M2M de Connectors
/// (<c>POST /connectors/accounts/{accountId}/send</c>, D3 §4.4) — reusa el mismo
/// <see cref="IPostmasterServiceTokenAcquirer"/> ya en producción para CloudStorage, mismo criterio de
/// "un solo adquirente de tokens M2M por servicio". A diferencia de <c>SmtpEmailSender</c> no hay
/// granularidad por destinatario individual: Connectors trata el envío como una sola llamada atómica,
/// así que <see cref="SendResult.RecipientOutcomes"/> queda todo-Sent o todo-Rejected.
/// </summary>
public sealed class ConnectorsSendClient(
    HttpClient httpClient,
    IPostmasterServiceTokenAcquirer tokenAcquirer,
    ILogger<ConnectorsSendClient> logger
) : IConnectedMailboxSender
{
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<SendResult> SendAsync(
        SentMessage message,
        RenderedContent content,
        ResolvedMailbox provider,
        string? inReplyToInternetMessageId,
        IReadOnlyList<string>? references,
        string? replyToProviderMessageId,
        IReadOnlyList<OutboundAttachmentBytes> attachments,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        CancellationToken ct
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(message.TenantId, ct);
        if (string.IsNullOrEmpty(token))
        {
            logger.LogWarning("No service token available to call Connectors for tenant {TenantId}.", message.TenantId);
            return Failed(message, "No Connectors credentials available.", MailboxSendFailure.ProviderUnavailable);
        }

        var request = BuildRequest(
            message,
            content,
            inReplyToInternetMessageId,
            references,
            replyToProviderMessageId,
            attachments,
            inlineAssets
        );
        try
        {
            using var response = await PostSendAsync(provider.AccountId, token, request, ct);
            return await ParseResponseAsync(response, message, ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Connectors send call failed for SentMessage {SentMessageId}.", message.Id);
            return Failed(message, ex.Message, MailboxSendFailure.ProviderUnavailable);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // Timeout: Connectors pudo haberlo enviado. La cancelación del host sigue de largo.
            logger.LogWarning(ex, "Connectors send call timed out for SentMessage {SentMessageId}.", message.Id);
            return Failed(
                message,
                $"{SendOutcomeReasons.MailboxOutcomeUnknown}: Connectors did not answer in time.",
                MailboxSendFailure.OutcomeUnknown
            );
        }
    }

    private static SendMessageRequestDto BuildRequest(
        SentMessage message,
        RenderedContent content,
        string? inReplyToInternetMessageId,
        IReadOnlyList<string>? references,
        string? replyToProviderMessageId,
        IReadOnlyList<OutboundAttachmentBytes> attachments,
        IReadOnlyList<InlineAssetBytes> inlineAssets
    ) =>
        new(
            message.TenantId,
            content.Subject,
            content.Html,
            content.Text,
            AddressesOf(message, RecipientType.To),
            AddressesOf(message, RecipientType.Cc),
            AddressesOf(message, RecipientType.Bcc),
            ReplyToDisplayAddress: null,
            inReplyToInternetMessageId,
            references,
            replyToProviderMessageId,
            attachments.Count == 0 ? null : attachments.Select(ToAttachmentDto).ToList(),
            inlineAssets.Count == 0 ? null : inlineAssets.Select(ToInlineAssetDto).ToList(),
            // Nuestro Message-ID: si el buzón lo respeta, el aviso de no entrega lo cita tal cual.
            OurMessageId.For(message.Id, message.FromAddress).ToString(),
            // SCR-PC: el mismo envío nunca sale dos veces por el buzón; el correo de Mail no cuenta para el tope diario.
            IdempotencyKeyFor(message),
            Automated: message.CorrespondenceDraftId is null
        );

    /// <summary>Clave estable por mensaje: una nueva entrega del mismo paso manda la misma.</summary>
    public static string IdempotencyKeyFor(SentMessage message) => $"pm-{message.Id:N}";

    private static SendMessageAttachmentRequestDto ToAttachmentDto(OutboundAttachmentBytes attachment) =>
        new(attachment.Filename, attachment.ContentType, Convert.ToBase64String(attachment.Content));

    // El FileName no viaja: un inline se referencia por ContentId, no se descarga.
    private static SendMessageInlineAssetRequestDto ToInlineAssetDto(InlineAssetBytes inline) =>
        new(inline.ContentId, inline.ContentType, Convert.ToBase64String(inline.Bytes));

    private static IReadOnlyList<string> AddressesOf(SentMessage message, RecipientType type) =>
        message
            .Recipients.Where(r => r.Type == type && r.Status != RecipientStatus.Suppressed)
            .Select(r => r.Address)
            .ToList();

    private async Task<HttpResponseMessage> PostSendAsync(
        Guid accountId,
        string token,
        SendMessageRequestDto request,
        CancellationToken ct
    )
    {
        // Con `using` + return directo (sin async/await), el finally del using dispone el
        // JsonContent de forma síncrona justo tras invocar SendAsync — antes de que la copia
        // asíncrona real del body al stream de red termine — y HttpConnection.SendRequestContentAsync
        // falla con ObjectDisposedException. Hace falta `await` dentro del using para que el
        // dispose ocurra después de que el envío termine.
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"connectors/accounts/{accountId}/send")
        {
            Content = JsonContent.Create(request, options: Json),
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await httpClient.SendAsync(httpRequest, ct);
    }

    private async Task<SendResult> ParseResponseAsync(
        HttpResponseMessage response,
        SentMessage message,
        CancellationToken ct
    )
    {
        if (response.IsSuccessStatusCode)
        {
            var payload = await response.Content.ReadFromJsonAsync<SendMessageResultDto>(Json, ct);
            return Succeeded(message, payload);
        }

        var error = await response.Content.ReadFromJsonAsync<ErrorDto>(Json, ct);
        var reason = error is null
            ? $"Connectors send failed ({(int)response.StatusCode})."
            : $"{error.Code}: {error.Message}";
        logger.LogWarning(
            "Connectors send rejected SentMessage {SentMessageId} ({Status}): {Reason}",
            message.Id,
            (int)response.StatusCode,
            reason
        );
        // El cupo por minuto de Connectors: el email no salió y el consumer lo difiere. El diario
        // (SendMessageHandler.QuotaExceeded) también es 429, pero reintentar en minutos no lo arregla.
        return IsPerMinuteThrottle(response, error)
            ? Failed(message, reason, MailboxSendFailure.Throttled, RetryAfterOf(response))
            : Failed(message, reason, FailureKindOf(response.StatusCode, error?.Code));
    }

    private static bool IsPerMinuteThrottle(HttpResponseMessage response, ErrorDto? error) =>
        response.StatusCode == HttpStatusCode.TooManyRequests
        && error?.Code is null or "SendMessageHandler.RateLimited" or "RateLimit.Exceeded";

    private static TimeSpan RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
            return delta;
        if (header?.Date is { } date && date > DateTimeOffset.UtcNow)
            return date - DateTimeOffset.UtcNow;
        return DefaultRetryAfter;
    }

    // El hilo se perdía acá: Correspondence lo necesita para seguir la conversación.
    private static SendResult Succeeded(SentMessage message, SendMessageResultDto? payload) =>
        new(
            true,
            payload?.ProviderMessageId,
            null,
            message
                .Recipients.Select(r => new RecipientSendOutcome(r.Id, r.Address, RecipientSendStatus.Sent, null))
                .ToList(),
            ProviderThreadId: payload?.ProviderThreadId,
            InternetMessageId: payload?.InternetMessageId
        );

    /// <summary>
    /// Traduce los códigos de Connectors a nuestro idioma. Es lo único que decide si conviene probar por
    /// el sistema: la culpa es del buzón o del proveedor, o del correo en sí.
    /// </summary>
    private static MailboxSendFailure FailureKindOf(HttpStatusCode status, string? code) =>
        code switch
        {
            "SendMessageHandler.AuthExpired"
            or "SendMessageHandler.PermissionDenied"
            or "SendMessageHandler.QuotaExceeded"
            or "SendMessageHandler.DailyCapReached"
            or "SendMessageHandler.AttachmentTooLarge"
            or "SendMessageHandler.Forbidden" => MailboxSendFailure.MailboxUnavailable,
            // Un intento anterior con la misma clave no dejó resultado: pudo haber salido.
            "SendMessageHandler.DuplicateInProgress" => MailboxSendFailure.OutcomeUnknown,
            "SendMessageHandler.TransientProviderError" or "SendMessageHandler.Timeout" =>
                MailboxSendFailure.ProviderUnavailable,
            "SendMessageHandler.InvalidRequest" => MailboxSendFailure.InvalidMessage,
            _ when code?.StartsWith("TenantEmailAccount.", StringComparison.Ordinal) == true =>
                MailboxSendFailure.MailboxUnavailable,
            _ when status == HttpStatusCode.NotFound => MailboxSendFailure.MailboxUnavailable,
            _ when (int)status >= 500 => MailboxSendFailure.ProviderUnavailable,
            _ => MailboxSendFailure.Unknown,
        };

    private static SendResult Failed(
        SentMessage message,
        string reason,
        MailboxSendFailure failure,
        TimeSpan? retryAfter = null
    ) =>
        new(
            false,
            null,
            reason,
            message
                .Recipients.Select(r => new RecipientSendOutcome(r.Id, r.Address, RecipientSendStatus.Rejected, reason))
                .ToList(),
            retryAfter,
            MailboxFailure: failure
        );

    private sealed record SendMessageRequestDto(
        Guid TenantId,
        string Subject,
        string Html,
        string? Text,
        IReadOnlyList<string> To,
        IReadOnlyList<string> Cc,
        IReadOnlyList<string> Bcc,
        string? ReplyToDisplayAddress,
        string? InReplyToInternetMessageId,
        IReadOnlyList<string>? References,
        string? ReplyToProviderMessageId,
        IReadOnlyList<SendMessageAttachmentRequestDto>? Attachments,
        IReadOnlyList<SendMessageInlineAssetRequestDto>? InlineAssets,
        string? ClientMessageId,
        string? IdempotencyKey = null,
        bool Automated = false
    );

    private sealed record SendMessageAttachmentRequestDto(string Filename, string ContentType, string ContentBase64);

    private sealed record SendMessageInlineAssetRequestDto(string ContentId, string ContentType, string ContentBase64);

    private sealed record SendMessageResultDto(
        string? ProviderMessageId,
        string? ProviderThreadId,
        DateTime SentAtUtc,
        string? InternetMessageId
    );

    private sealed record ErrorDto(string Code, string Message);
}
