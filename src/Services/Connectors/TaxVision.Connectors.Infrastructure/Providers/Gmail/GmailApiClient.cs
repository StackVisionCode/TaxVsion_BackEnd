using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Infrastructure.Resilience;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Utils;
using Polly.CircuitBreaker;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Application.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Observability;

namespace TaxVision.Connectors.Infrastructure.Providers.Gmail;

/// <summary>
/// Client de Gmail API — Inbox-only forzado (D1, §34.5): history y lookups siempre filtran
/// <c>labelId=INBOX</c>, nunca sincroniza el mailbox completo aunque la API lo permita por default.
/// Nunca pide <c>format=full</c> acá — eso es Fase 8 (body fetch bajo demanda). Toda llamada pasa por
/// un <see cref="HttpResiliencePipeline"/> propio (F24, clave <c>"Gmail:messages"</c> — separado del
/// breaker de OAuth refresh) que reintenta fallos de red transitorios y abre tras fallos consecutivos.
/// </summary>
public sealed class GmailApiClient(
    HttpClient httpClient,
    IOAuthTokenManager tokenManager,
    IProviderRateLimiter rateLimiter,
    HttpResiliencePipelineRegistry circuitBreakers,
    ILogger<GmailApiClient> logger
) : IEmailProviderClient, IOutboundEmailProviderClient, ISentMessageLookupClient
{
    private const string BaseUrl = "https://gmail.googleapis.com/gmail/v1/users/me";
    private const int MaxHistoryPages = 10;

    /// <summary>Cuántos mensajes recientes del INBOX se traen al resincronizar desde cero.</summary>
    private const int ResyncRecentMessages = 50;

    /// <summary>Ids por página de la re-sincronización por fecha (CON-07).</summary>
    private const int ResyncPageSize = 100;

    private static readonly JsonSerializerOptions SendRequestJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public ProviderCode ProviderCode => ProviderCode.Gmail;

    public async Task<HistoryPage> GetHistoryAsync(
        Guid accountId,
        Guid tenantId,
        string? sinceCursor,
        DateTime? firstSyncFromUtc = null,
        CancellationToken ct = default
    )
    {
        var messageIds = new List<string>();
        var pageToken = (string?)null;
        var latestHistoryId = sinceCursor;
        var lastRecordId = (string?)null;
        var hasMore = false;

        for (var page = 0; page < MaxHistoryPages; page++)
        {
            var url =
                $"{BaseUrl}/history?labelId=INBOX&historyTypes=messageAdded"
                + (sinceCursor is not null ? $"&startHistoryId={Uri.EscapeDataString(sinceCursor)}" : string.Empty)
                + (pageToken is not null ? $"&pageToken={Uri.EscapeDataString(pageToken)}" : string.Empty);

            var payload = await SendCoreAsync<GmailHistoryResponse>(accountId, tenantId, url, ct, notFoundAsNull: true);
            if (payload is null)
            {
                // 404: el historyId ya no existe en Gmail (se guarda ~1 semana). Sin esto la cuenta quedaba trabada.
                return await ResyncFromRecentAsync(accountId, tenantId, ct);
            }

            foreach (var record in payload.History ?? [])
            {
                lastRecordId = record.Id ?? lastRecordId;
                foreach (var added in record.MessagesAdded ?? [])
                {
                    if (added.Message?.LabelIds?.Contains("INBOX") ?? true)
                        messageIds.Add(added.Message!.Id);
                }
            }

            if (payload.HistoryId is not null)
                latestHistoryId = payload.HistoryId;

            if (string.IsNullOrEmpty(payload.NextPageToken))
                break;

            pageToken = payload.NextPageToken;
            hasMore = page == MaxHistoryPages - 1;
        }

        // Si quedaron páginas sin leer, se sigue desde el último registro leído; saltar al historyId
        // actual del buzón perdía todo lo que venía después de la página 10.
        var nextCursor = hasMore && lastRecordId is not null ? lastRecordId : latestHistoryId;
        return new HistoryPage(messageIds, nextCursor, hasMore);
    }

    /// <summary>
    /// Vuelve a empezar desde el historyId actual y entrega los mensajes recientes del INBOX.
    /// Correspondence descarta los que ya tenía por InternetMessageId.
    /// </summary>
    private async Task<HistoryPage> ResyncFromRecentAsync(Guid accountId, Guid tenantId, CancellationToken ct)
    {
        logger.LogWarning("Gmail history expired for account {AccountId}; resyncing from recent INBOX.", accountId);

        var profile = await SendAsync<GmailProfileResponse>(accountId, tenantId, $"{BaseUrl}/profile", ct);
        var recent = await SendAsync<GmailMessageListResponse>(
            accountId,
            tenantId,
            $"{BaseUrl}/messages?labelIds=INBOX&maxResults={ResyncRecentMessages}",
            ct
        );

        var ids = new List<string>();
        foreach (var message in recent.Messages ?? [])
            ids.Add(message.Id);
        // La lista viene de más nuevo a más viejo; se publica en orden de llegada.
        ids.Reverse();

        return new HistoryPage(ids, profile.HistoryId, HasMore: false);
    }

    /// <summary>Filtro de fecha de Gmail (segundos Unix): no depende del history, que se guarda ~7 días.</summary>
    public async Task<InboxMessageIdPage> ListInboxMessageIdsAsync(
        Guid accountId,
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        string? pageToken,
        CancellationToken ct = default
    )
    {
        var query = $"after:{ToUnixSeconds(fromUtc)} before:{ToUnixSeconds(toUtc)}";
        var url =
            $"{BaseUrl}/messages?labelIds=INBOX&maxResults={ResyncPageSize}&q={Uri.EscapeDataString(query)}"
            + (pageToken is not null ? $"&pageToken={Uri.EscapeDataString(pageToken)}" : string.Empty);
        var payload = await SendAsync<GmailMessageListResponse>(accountId, tenantId, url, ct);

        var ids = (payload.Messages ?? []).Select(m => m.Id).ToList();
        // Gmail lista de más nuevo a más viejo; se publica en orden de llegada.
        ids.Reverse();
        return new InboxMessageIdPage(ids, string.IsNullOrEmpty(payload.NextPageToken) ? null : payload.NextPageToken);
    }

    /// <summary>SCR-PC: busca en enviados por Message-ID (operador <c>rfc822msgid:</c>), sin bajar el mensaje.</summary>
    public async Task<bool> SentMessageExistsAsync(
        Guid accountId,
        Guid tenantId,
        string internetMessageId,
        CancellationToken ct = default
    )
    {
        var query = $"in:sent rfc822msgid:{internetMessageId.Trim().Trim('<', '>')}";
        var url = $"{BaseUrl}/messages?maxResults=1&q={Uri.EscapeDataString(query)}";
        var payload = await SendAsync<GmailMessageListResponse>(accountId, tenantId, url, ct);
        return payload.Messages is { Count: > 0 };
    }

    private static long ToUnixSeconds(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    // Sin lote nativo: uno por uno.
    public Task<IReadOnlyList<ProviderMessageFetch>> GetMessagesAsync(
        Guid accountId,
        Guid tenantId,
        IReadOnlyList<string> providerMessageIds,
        CancellationToken ct = default
    ) => this.GetMessagesOneByOneAsync(accountId, tenantId, providerMessageIds, ct);

    public async Task<RawMessage> GetMessageAsync(
        Guid accountId,
        Guid tenantId,
        string providerMessageId,
        CancellationToken ct = default
    )
    {
        // format=full (no metadata): con metadata las partes NO traen attachmentId, así que los
        // adjuntos no se detectaban (HasAttachments quedaba false y el correo entraba sin adjunto).
        // Con full sí vienen las partes con attachmentId — los BYTES siguen sin descargarse (van
        // aparte por GetAttachmentAsync), respetando la regla dura de "nunca bytes proactivos".
        var url = $"{BaseUrl}/messages/{providerMessageId}?format=full";
        var payload = await SendAsync<GmailFullMessageResponse>(accountId, tenantId, url, ct);

        var headers = payload.Payload?.Headers ?? [];
        string? Header(string name) =>
            headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

        // Recursivo: un adjunto suele venir anidado (multipart/mixed → multipart/alternative + parte-adjunto).
        var attachments = new List<RawMessageAttachment>();
        if (payload.Payload is not null)
            CollectAttachments(payload.Payload, attachments);

        var references = (Header("References") ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        return new RawMessage(
            payload.Id,
            payload.ThreadId,
            Header("Message-ID"),
            Header("In-Reply-To"),
            references,
            ParseAddress(Header("From")),
            ParseDisplayName(Header("From")),
            SplitAddresses(Header("To")),
            SplitAddresses(Header("Cc")),
            SplitAddresses(Header("Bcc")),
            Header("Subject") ?? string.Empty,
            payload.Snippet ?? string.Empty,
            ParseInternalDate(payload.InternalDate),
            attachments,
            AuthenticationResultsHeaderParser.Parse(Header("Authentication-Results")),
            payload.Payload?.MimeType
        );
    }

    /// <summary>Fetch completo (Fase 8) — a diferencia de GetMessageAsync, acá SÍ se pide format=full y se camina el árbol MIME para extraer html/text (nunca bytes de attachments, esos quedan solo como metadata).</summary>
    public async Task<byte[]> GetRawMessageAsync(
        Guid accountId,
        Guid tenantId,
        string providerMessageId,
        CancellationToken ct = default
    )
    {
        var payload = await SendAsync<GmailRawMessageResponse>(
            accountId,
            tenantId,
            $"{BaseUrl}/messages/{providerMessageId}?format=raw",
            ct
        );
        var raw = payload.Raw ?? string.Empty;
        var base64 = raw.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
    }

    public async Task<MessageBody> GetMessageBodyAsync(
        Guid accountId,
        Guid tenantId,
        string providerMessageId,
        CancellationToken ct = default
    )
    {
        var url = $"{BaseUrl}/messages/{providerMessageId}?format=full";
        var payload = await SendAsync<GmailFullMessageResponse>(accountId, tenantId, url, ct);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in payload.Payload?.Headers ?? [])
            headers.TryAdd(header.Name, header.Value);

        var accumulator = new BodyAccumulator();
        if (payload.Payload is not null)
            WalkParts(payload.Payload, accumulator);

        return new MessageBody(
            payload.SizeEstimate,
            accumulator.Html,
            accumulator.Text,
            headers,
            accumulator.Attachments
        );
    }

    /// <summary>Camina el árbol MIME juntando SOLO metadata de adjuntos (nombre/id/tipo/tamaño), nunca bytes.</summary>
    private static void CollectAttachments(GmailFullMessagePayload part, List<RawMessageAttachment> attachments)
    {
        if (!string.IsNullOrEmpty(part.Filename) && part.Body?.AttachmentId is not null)
            attachments.Add(
                new RawMessageAttachment(
                    part.Body!.AttachmentId!,
                    part.Filename!,
                    part.MimeType ?? "application/octet-stream",
                    part.Body.Size,
                    part.PartId
                )
            );

        foreach (var child in part.Parts ?? [])
            CollectAttachments(child, attachments);
    }

    private static void WalkParts(GmailFullMessagePayload part, BodyAccumulator accumulator)
    {
        var isAttachment = !string.IsNullOrEmpty(part.Filename) && part.Body?.AttachmentId is not null;
        if (isAttachment)
        {
            accumulator.Attachments.Add(
                new RawMessageAttachment(
                    part.Body!.AttachmentId!,
                    part.Filename!,
                    part.MimeType ?? "application/octet-stream",
                    part.Body.Size
                )
            );
        }
        else if (
            string.Equals(part.MimeType, "text/html", StringComparison.OrdinalIgnoreCase) && part.Body?.Data is not null
        )
        {
            accumulator.Html ??= DecodeBase64UrlText(part.Body.Data);
        }
        else if (
            string.Equals(part.MimeType, "text/plain", StringComparison.OrdinalIgnoreCase)
            && part.Body?.Data is not null
        )
        {
            accumulator.Text ??= DecodeBase64UrlText(part.Body.Data);
        }

        foreach (var child in part.Parts ?? [])
            WalkParts(child, accumulator);
    }

    private static string DecodeBase64UrlText(string data) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(Base64UrlToBase64(data)));

    private sealed class BodyAccumulator
    {
        public string? Html;
        public string? Text;
        public List<RawMessageAttachment> Attachments { get; } = [];
    }

    public async Task<Stream> GetAttachmentAsync(
        Guid accountId,
        Guid tenantId,
        string providerMessageId,
        string attachmentId,
        CancellationToken ct = default
    )
    {
        var url = $"{BaseUrl}/messages/{providerMessageId}/attachments/{attachmentId}";
        var payload = await SendAsync<GmailAttachmentResponse>(accountId, tenantId, url, ct);
        var bytes = Convert.FromBase64String(Base64UrlToBase64(payload.Data ?? string.Empty));
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>D3 §3.4 — arma un MIME real (MimeKit), resuelve threadId cuando es un reply, y comparte el mismo breaker "Gmail:messages" que el read path (mismo cupo real de Google, D3 §2.1).</summary>
    public async Task<SendMessageResult> SendMessageAsync(
        Guid accountId,
        Guid tenantId,
        string fromAddress,
        string? fromDisplayName,
        OutboundMessage message,
        CancellationToken ct = default
    )
    {
        var threadId = await ResolveThreadIdAsync(accountId, tenantId, message.ReplyToProviderMessageId, ct);
        var (raw, ourMessageId) = BuildRawMimeBase64Url(fromAddress, fromDisplayName, message);
        var requestBody = JsonSerializer.Serialize(new GmailSendRequest(raw, threadId), SendRequestJsonOptions);

        var response = await SendWriteRequestAsync(accountId, tenantId, $"{BaseUrl}/messages/send", requestBody, ct);
        if (!response.IsSuccessStatusCode)
        {
            var exception = await BuildSendExceptionAsync(response, ct);
            RecordSendFailureMetric(exception.Reason);
            throw exception;
        }

        var parsed = await response.Content.ReadFromJsonAsync<GmailSendResponse>(cancellationToken: ct);
        if (parsed is null)
        {
            RecordSendFailureMetric(SendFailureReason.TransientProviderError);
            throw new OutboundEmailSendException(
                SendFailureReason.TransientProviderError,
                "Gmail API returned an empty response body for send."
            );
        }

        ConnectorsMetrics.MessagesSent.Add(1, new KeyValuePair<string, object?>("provider", "Gmail"));
        var internetMessageId = await ReadSentMessageIdAsync(accountId, tenantId, parsed.Id, ourMessageId, ct);
        return new SendMessageResult(parsed.Id, parsed.ThreadId, DateTime.UtcNow, internetMessageId);
    }

    /// <summary>
    /// Gmail puede reescribir el Message-ID al enviar: se lee el que quedó. Si la lectura falla, el
    /// correo ya salió; se devuelve el que pusimos y no se rompe el envío.
    /// </summary>
    private async Task<string> ReadSentMessageIdAsync(
        Guid accountId,
        Guid tenantId,
        string gmailMessageId,
        string ourMessageId,
        CancellationToken ct
    )
    {
        try
        {
            var sent = await SendAsync<GmailFullMessageResponse>(
                accountId,
                tenantId,
                $"{BaseUrl}/messages/{gmailMessageId}?format=metadata&metadataHeaders=Message-ID",
                ct
            );
            var header = sent.Payload?.Headers?.Find(h =>
                string.Equals(h.Name, "Message-ID", StringComparison.OrdinalIgnoreCase)
            );
            return string.IsNullOrWhiteSpace(header?.Value) ? ourMessageId : header.Value.Trim().Trim('<', '>');
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the Message-ID of sent Gmail message {MessageId}.", gmailMessageId);
            return ourMessageId;
        }
    }

    private static void RecordSendFailureMetric(SendFailureReason reason) =>
        ConnectorsMetrics.SendFailures.Add(
            1,
            new KeyValuePair<string, object?>("provider", "Gmail"),
            new KeyValuePair<string, object?>("reason", reason.ToString())
        );

    /// <summary>Gmail requiere threadId + headers References/In-Reply-To juntos para threadear (D3 §6.1) — ninguno solo alcanza.</summary>
    private async Task<string?> ResolveThreadIdAsync(
        Guid accountId,
        Guid tenantId,
        string? replyToProviderMessageId,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(replyToProviderMessageId))
            return null;

        try
        {
            var original = await GetMessageAsync(accountId, tenantId, replyToProviderMessageId, ct);
            return original.ProviderThreadId;
        }
        catch (EmailProviderException ex)
        {
            throw new OutboundEmailSendException(
                SendFailureReason.InvalidRequest,
                $"Could not resolve the original message to reply to: {ex.Message}",
                ex
            );
        }
    }

    private static (string Raw, string MessageId) BuildRawMimeBase64Url(
        string fromAddress,
        string? fromDisplayName,
        OutboundMessage message
    )
    {
        MimeMessage mime;
        try
        {
            mime = OutboundMimeBuilder.Build(fromAddress, fromDisplayName, message);
        }
        catch (ParseException ex)
        {
            throw new OutboundEmailSendException(
                SendFailureReason.InvalidRequest,
                $"Invalid email address in outbound message: {ex.Message}",
                ex
            );
        }

        using var stream = new MemoryStream();
        mime.WriteTo(stream);
        var raw = Convert.ToBase64String(stream.ToArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return (raw, mime.MessageId ?? string.Empty);
    }

    /// <summary>Taxonomía normalizada D3 §8 — el string exacto <c>insufficientPermissions</c> para problemas de scope no está confirmado en la doc canónica de Gmail (nota honesta del research), se trata como PermissionDenied genérico.</summary>
    private static async Task<OutboundEmailSendException> BuildSendExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct
    )
    {
        var status = (int)response.StatusCode;
        var reason = await TryReadGmailErrorReasonAsync(response, ct);

        var category = status switch
        {
            401 => SendFailureReason.AuthExpired,
            403 when IsQuotaReason(reason) => SendFailureReason.QuotaExceeded,
            403 => SendFailureReason.PermissionDenied,
            429 => SendFailureReason.QuotaExceeded,
            400 => SendFailureReason.InvalidRequest,
            >= 500 => SendFailureReason.TransientProviderError,
            _ => SendFailureReason.TransientProviderError,
        };

        return new OutboundEmailSendException(
            category,
            $"Gmail send returned HTTP {status}" + (reason is null ? "." : $" ({reason}).")
        );
    }

    private static bool IsQuotaReason(string? reason) =>
        reason is "dailyLimitExceeded" or "userRateLimitExceeded" or "rateLimitExceeded";

    private static async Task<string?> TryReadGmailErrorReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var payload = await response.Content.ReadFromJsonAsync<GmailErrorResponse>(cancellationToken: ct);
            return payload?.Error?.Errors?.FirstOrDefault()?.Reason;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<T> SendAsync<T>(Guid accountId, Guid tenantId, string url, CancellationToken ct)
        where T : class =>
        // Sin notFoundAsNull un 404 lanza, así que nunca vuelve null.
        (await SendCoreAsync<T>(accountId, tenantId, url, ct, notFoundAsNull: false))!;

    private async Task<T?> SendCoreAsync<T>(
        Guid accountId,
        Guid tenantId,
        string url,
        CancellationToken ct,
        bool notFoundAsNull
    )
        where T : class
    {
        await rateLimiter.WaitForSlotAsync(ProviderCode, tenantId, ct);

        var tokenResult = await tokenManager.GetValidAccessTokenAsync(accountId, ct);
        if (tokenResult.IsFailure)
            throw new EmailProviderException(
                $"Could not obtain a valid access token: {tokenResult.Error.Message}",
                requiresReconnect: OAuthTokenErrorCodes.RequiresReconnect(tokenResult.Error.Code)
            );

        var breaker = circuitBreakers.GetOrCreate("Gmail:messages");
        HttpResponseMessage response;
        try
        {
            response = await breaker.ExecuteAsync(
                token => SendWithRetryAfterAsync(url, HttpMethod.Get, null, tokenResult.Value, token),
                ct
            );
        }
        catch (BrokenCircuitException ex)
        {
            throw new EmailProviderException("Gmail API circuit breaker is open — too many recent failures.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new EmailProviderException("Gmail API request failed (network error) after retries.", ex);
        }

        if (notFoundAsNull && response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Gmail API request to {Url} returned HTTP {Status}.", url, (int)response.StatusCode);
            // 404: el mensaje ya no existe (borrado entre history y fetch); lo demás es transitorio.
            throw new EmailProviderException(
                $"Gmail API returned HTTP {(int)response.StatusCode}.",
                isNotFound: response.StatusCode == HttpStatusCode.NotFound
            );
        }

        var parsed = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
        return parsed ?? throw new EmailProviderException("Gmail API returned an empty response body.");
    }

    /// <summary>Mismo pipeline rate-limit+token+breaker que <see cref="SendAsync{T}"/>, pero para el path de envío — lanza <see cref="OutboundEmailSendException"/> en vez de <see cref="EmailProviderException"/> (D3 §8, el caller necesita saber la razón normalizada, no solo que algo falló).</summary>
    private async Task<HttpResponseMessage> SendWriteRequestAsync(
        Guid accountId,
        Guid tenantId,
        string url,
        string jsonBody,
        CancellationToken ct
    )
    {
        await rateLimiter.WaitForSlotAsync(ProviderCode, tenantId, ct);

        var tokenResult = await tokenManager.GetValidAccessTokenAsync(accountId, ct);
        if (tokenResult.IsFailure)
            throw new OutboundEmailSendException(
                SendFailureReason.AuthExpired,
                $"Could not obtain a valid access token: {tokenResult.Error.Message}"
            );

        var breaker = circuitBreakers.GetOrCreate("Gmail:messages");
        try
        {
            return await breaker.ExecuteAsync(
                token => SendWithRetryAfterAsync(url, HttpMethod.Post, jsonBody, tokenResult.Value, token),
                ct
            );
        }
        catch (BrokenCircuitException ex)
        {
            throw new OutboundEmailSendException(
                SendFailureReason.TransientProviderError,
                "Gmail API circuit breaker is open — too many recent failures.",
                ex
            );
        }
        catch (HttpRequestException ex)
        {
            throw new OutboundEmailSendException(
                SendFailureReason.TransientProviderError,
                "Gmail API request failed (network error) after retries.",
                ex
            );
        }
    }

    private async Task<HttpResponseMessage> SendWithRetryAfterAsync(
        string url,
        HttpMethod method,
        string? jsonBody,
        string accessToken,
        CancellationToken ct
    )
    {
        var response = await SendOnceAsync(url, method, jsonBody, accessToken, ct);
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
            return response;

        var retryAfter = ParseRetryAfter(response) ?? TimeSpan.FromSeconds(5);
        await rateLimiter.RecordRateLimitedAsync(ProviderCode, retryAfter, ct);
        logger.LogWarning("Gmail API rate limited — waiting {RetryAfter} before retrying {Url}.", retryAfter, url);
        await Task.Delay(retryAfter, ct);

        return await SendOnceAsync(url, method, jsonBody, accessToken, ct);
    }

    /// <summary>
    /// Deja propagar <see cref="HttpRequestException"/> sin envolver — el pipeline Polly del circuit
    /// breaker (Fase 10) la reintenta antes de que <see cref="SendAsync{T}"/>/<see cref="SendWriteRequestAsync"/>
    /// la conviertan en su excepción respectiva. Arma un <see cref="StringContent"/> nuevo en cada
    /// llamada (nunca reusa la instancia) — <c>HttpRequestMessage.Dispose()</c> dispone su <c>Content</c>,
    /// así que reusar el mismo content entre el intento original y el retry de 429 rompería el segundo intento.
    /// </summary>
    private async Task<HttpResponseMessage> SendOnceAsync(
        string url,
        HttpMethod method,
        string? jsonBody,
        string accessToken,
        CancellationToken ct
    )
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (jsonBody is not null)
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return await httpClient.SendAsync(request, ct);
    }

    private static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null)
            return null;
        if (header.Delta is { } delta)
            return delta;
        if (header.Date is { } date)
            return date - DateTimeOffset.UtcNow;
        return null;
    }

    /// <summary>
    /// El header From de Gmail viene como <c>"Nombre &lt;a@b.com&gt;"</c> — se extrae la dirección pelada
    /// (igual que Graph, que ya usa <c>EmailAddress.Address</c>) para que Correspondence pueda matchear
    /// al customer por su email; sin esto el From con nombre nunca matcheaba y el correo entrante se
    /// descartaba como "sin customer". Si el header no parsea, se devuelve tal cual.
    /// </summary>
    private static string ParseAddress(string? headerValue) =>
        !string.IsNullOrWhiteSpace(headerValue) && MailboxAddress.TryParse(headerValue, out var mailbox)
            ? mailbox.Address
            : headerValue ?? string.Empty;

    /// <summary>Nombre para mostrar del header (ej. "Manuel Mena" en `Manuel Mena &lt;a@b.com&gt;`). Null si viene pelado.</summary>
    private static string? ParseDisplayName(string? headerValue) =>
        !string.IsNullOrWhiteSpace(headerValue)
        && MailboxAddress.TryParse(headerValue, out var mailbox)
        && !string.IsNullOrWhiteSpace(mailbox.Name)
            ? mailbox.Name
            : null;

    private static IReadOnlyList<string> SplitAddresses(string? headerValue) =>
        string.IsNullOrWhiteSpace(headerValue)
            ? []
            : headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static DateTime ParseInternalDate(string? internalDateMillis) =>
        long.TryParse(internalDateMillis, out var millis)
            ? DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime
            : DateTime.UtcNow;

    private static string Base64UrlToBase64(string base64Url)
    {
        var base64 = base64Url.Replace('-', '+').Replace('_', '/');
        return base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
    }

    private sealed record GmailHistoryResponse
    {
        [JsonPropertyName("history")]
        public List<GmailHistoryRecord>? History { get; init; }

        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; init; }

        [JsonPropertyName("historyId")]
        public string? HistoryId { get; init; }
    }

    private sealed record GmailHistoryRecord
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("messagesAdded")]
        public List<GmailMessageAdded>? MessagesAdded { get; init; }
    }

    private sealed record GmailMessageAdded
    {
        [JsonPropertyName("message")]
        public GmailHistoryMessageRef? Message { get; init; }
    }

    private sealed record GmailHistoryMessageRef
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("labelIds")]
        public List<string>? LabelIds { get; init; }
    }

    private sealed record GmailProfileResponse
    {
        [JsonPropertyName("historyId")]
        public string? HistoryId { get; init; }
    }

    private sealed record GmailMessageListResponse
    {
        [JsonPropertyName("messages")]
        public List<GmailHistoryMessageRef>? Messages { get; init; }

        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; init; }
    }

    private sealed record GmailHeader
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        [JsonPropertyName("value")]
        public string Value { get; init; } = string.Empty;
    }

    private sealed record GmailAttachmentResponse
    {
        [JsonPropertyName("size")]
        public long Size { get; init; }

        [JsonPropertyName("data")]
        public string? Data { get; init; }
    }

    private sealed record GmailFullMessageResponse
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("threadId")]
        public string? ThreadId { get; init; }

        [JsonPropertyName("snippet")]
        public string? Snippet { get; init; }

        [JsonPropertyName("internalDate")]
        public string? InternalDate { get; init; }

        [JsonPropertyName("sizeEstimate")]
        public long SizeEstimate { get; init; }

        [JsonPropertyName("payload")]
        public GmailFullMessagePayload? Payload { get; init; }
    }

    /// <summary>Auto-referenciado: <c>Parts</c> puede anidar multipart/alternative dentro de multipart/mixed arbitrariamente.</summary>
    private sealed record GmailFullMessagePayload
    {
        [JsonPropertyName("partId")]
        public string? PartId { get; init; }

        [JsonPropertyName("mimeType")]
        public string? MimeType { get; init; }

        [JsonPropertyName("filename")]
        public string? Filename { get; init; }

        [JsonPropertyName("headers")]
        public List<GmailHeader>? Headers { get; init; }

        [JsonPropertyName("body")]
        public GmailFullMessagePartBody? Body { get; init; }

        [JsonPropertyName("parts")]
        public List<GmailFullMessagePayload>? Parts { get; init; }
    }

    private sealed record GmailFullMessagePartBody
    {
        [JsonPropertyName("attachmentId")]
        public string? AttachmentId { get; init; }

        [JsonPropertyName("size")]
        public long Size { get; init; }

        [JsonPropertyName("data")]
        public string? Data { get; init; }
    }

    private sealed record GmailRawMessageResponse
    {
        [JsonPropertyName("raw")]
        public string? Raw { get; init; }
    }

    private sealed record GmailSendRequest(
        [property: JsonPropertyName("raw")] string Raw,
        [property: JsonPropertyName("threadId")] string? ThreadId
    );

    private sealed record GmailSendResponse
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("threadId")]
        public string? ThreadId { get; init; }
    }

    private sealed record GmailErrorResponse
    {
        [JsonPropertyName("error")]
        public GmailErrorDetail? Error { get; init; }
    }

    private sealed record GmailErrorDetail
    {
        [JsonPropertyName("errors")]
        public List<GmailErrorItem>? Errors { get; init; }
    }

    private sealed record GmailErrorItem
    {
        [JsonPropertyName("reason")]
        public string? Reason { get; init; }
    }
}
