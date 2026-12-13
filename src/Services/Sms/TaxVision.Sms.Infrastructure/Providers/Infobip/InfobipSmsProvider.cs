using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Resilience;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using TaxVision.Sms.Application.Providers;

namespace TaxVision.Sms.Infrastructure.Providers.Infobip;

/// <summary>
/// Adapter del proveedor <b>Infobip</b> (https://www.infobip.com/docs/api). El body/response de Infobip
/// son ANIDADOS (<c>messages[].destinations[].to</c>, <c>messages[].status.groupName</c>), forma que el
/// adapter genérico plano no puede expresar — por eso es un adapter dedicado (el caso "otro adapter"
/// que la arquitectura contempla).
/// <list type="bullet">
///   <item>Auth: header propio de Infobip <c>Authorization: App {apiKey}</c> (NO Basic/Bearer). La
///   API key es SECRETA — viene por env/secret-manager en <see cref="SmsAuthConfig.Credential"/>, nunca
///   hardcoded.</item>
///   <item>Envío: <c>POST {BaseUrl}/sms/2/text/advanced</c> con
///   <c>{ messages:[{ destinations:[{to}], from, text }] }</c>; se lee <c>messages[0].messageId</c> y
///   <c>messages[0].status.groupName</c> (REJECTED ⇒ no aceptado).</item>
///   <item>DLR: Infobip empuja reportes de entrega a un <c>notifyUrl</c> (webhook) con
///   <c>results[].status.groupName</c> (DELIVERED/UNDELIVERABLE/REJECTED/EXPIRED/PENDING).</item>
///   <item>Inbound (MO): <c>results[].from</c> + <c>results[].text</c> (STOP/START/HELP).</item>
/// </list>
/// <c>BaseUrl</c> (ej. <c>https://vyg8je.api.infobip.com</c>) y <c>SenderId</c> se configuran en
/// <c>Sms:Providers:infobip</c>. La firma de webhook de Infobip debe confirmarse contra la cuenta; acá
/// se valida por HMAC si se configura <c>Webhook.Secret</c>, fail-closed si no.
/// </summary>
[SmsProvider(ProviderCode)]
public sealed class InfobipSmsProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<SmsProvidersOptions> options,
    HttpResiliencePipelineRegistry resilience,
    ILogger<InfobipSmsProvider> logger
) : ISmsProvider
{
    public const string ProviderCode = "infobip";
    private const string DefaultSendPath = "/sms/2/text/advanced";
    private const string LogsPath = "/sms/1/logs";
    private const string StatusWebhookPath = "/sms/webhooks/infobip/status";

    // Encoder relajado: emite '+' del E.164 literal (no +) para un body limpio y legible.
    private static readonly JsonSerializerOptions BodyJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Code => ProviderCode;

    private SmsProviderConfig Config =>
        options.Value.Providers.TryGetValue(ProviderCode, out var cfg)
            ? cfg
            : throw new InvalidOperationException($"Sms:Providers:{ProviderCode} is not configured.");

    /// <summary>Capacidades reales de Infobip para SMS de texto: DLR y MO por webhook, bulk nativo,
    /// sin media en este endpoint (MMS es un flujo aparte). Fijas en código, no configurables.</summary>
    public SmsProviderCapabilities Capabilities { get; } =
        new()
        {
            SupportsDeliveryReceipts = true,
            SupportsInbound = true,
            SupportsBulkSend = true,
            SupportsStatusPull = true, // Infobip expone GET /sms/1/logs (consulta de estado por messageId).
            MaxBatchSize = 1000,
            SupportsMedia = false,
            SupportsMultipleMedia = false,
            MaxMediaItems = 0,
            MaxMediaSizeBytes = 0,
            AllowedMediaTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };

    public async Task<Result<SmsSendResult>> SendAsync(SmsSendRequest request, CancellationToken ct = default)
    {
        var config = Config;
        var http = httpClientFactory.CreateClient(nameof(InfobipSmsProvider));

        // Un HttpRequestMessage (y su HttpContent) solo se puede ENVIAR una vez: reusar la misma instancia
        // entre reintentos del pipeline lanza "The request message was already sent". Por eso se construye
        // FRESCO en cada intento, dentro del callback de resiliencia.
        HttpRequestMessage BuildHttpRequest()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, BuildUrl(config))
            {
                Content = BuildBody(
                    SmsCodeLineNumbers.SenderFor(config, request),
                    request.To,
                    request.Body,
                    NotifyUrl()
                ),
            };
            ApplyInfobipAuth(req, config.Auth.Credential);
            return req;
        }

        try
        {
            var breaker = resilience.GetOrCreateWithoutRetry(nameof(InfobipSmsProvider));
            using var response = await breaker.ExecuteAsync(
                async token =>
                {
                    using var httpRequest = BuildHttpRequest();
                    return await SmsSendHttp.SendAsync(http, httpRequest, token);
                },
                ct
            );
            var payload = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Infobip returned {StatusCode} for {To}.", (int)response.StatusCode, request.To);
                return Result.Success(new SmsSendResult(false, null, CanonicalError(response.StatusCode), payload));
            }

            var (parsed, messageId, groupName) = ParseSendResponse(payload);
            if (!parsed)
                return Result.Success(new SmsSendResult(false, null, "providerRejected", payload));

            // Rechazo síncrono en la respuesta de envío (ej. REJECTED_NOT_ENOUGH_CREDITS → groupName REJECTED).
            var rejected = MapGroupName(groupName) is SmsCanonicalStatus.Failed or SmsCanonicalStatus.Undeliverable;
            if (rejected)
                return Result.Success(new SmsSendResult(false, messageId, "providerRejected", groupName));

            return Result.Success(new SmsSendResult(true, messageId ?? Guid.NewGuid().ToString("N"), null, null));
        }
        catch (Exception ex) when (SmsSendHttp.IsOutcomeUnknown(ex))
        {
            // La petición pudo llegar al proveedor: resultado desconocido, sin failover.
            logger.LogWarning(ex, "Infobip timed out or lost the connection for {To}; outcome unknown.", request.To);
            return Result.Success(
                new SmsSendResult(
                    false,
                    null,
                    SmsSendFailure.OutcomeUnknown,
                    "Provider timeout or connection lost; outcome unknown."
                )
            );
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException)
        {
            logger.LogWarning(ex, "Infobip request failed for {To}.", request.To);
            return Result.Success(new SmsSendResult(false, null, "providerUnavailable", "Could not reach Infobip."));
        }
    }

    public async Task<Result<IReadOnlyList<SmsSendResult>>> SendBatchAsync(
        IReadOnlyList<SmsSendRequest> requests,
        CancellationToken ct = default
    )
    {
        // Infobip acepta múltiples messages en una llamada; por simplicidad y para no perder el
        // mapeo 1:1 request↔resultado, se envía por mensaje (idéntico contrato que el resto).
        var results = new List<SmsSendResult>(requests.Count);
        foreach (var r in requests)
            results.Add((await SendAsync(r, ct)).Value);
        return Result.Success<IReadOnlyList<SmsSendResult>>(results);
    }

    public Result<SmsSignatureCheck> VerifySignature(
        string rawPayload,
        string signatureHeader,
        string secret,
        string requestUrl = ""
    )
    {
        if (string.IsNullOrEmpty(secret))
            return Result.Success(new SmsSignatureCheck(false, "No webhook secret configured for Infobip."));

        // Infobip firma el CUERPO CRUDO con HMAC-SHA256 (doc Subscriptions → authentication-settings:
        // "Calculate HMAC-SHA256 of the raw request body ... Do not parse, reformat, strip whitespace").
        // El NOMBRE del header y el FORMATO de la firma dependen de la config de la suscripción/cuenta
        // (el default de Infobip es X-Hub-Signature, estilo GitHub → normalmente "sha256=<hex>"); por eso
        // aceptamos las variantes usuales: prefijo de algoritmo opcional ("sha256=") y hex o base64. El
        // controller ya recolecta X-Hub-Signature entre los posibles headers.
        var provided = (signatureHeader ?? string.Empty).Trim();
        var eq = provided.IndexOf('=');
        if (eq > 0 && provided.AsSpan(0, eq).StartsWith("sha", StringComparison.OrdinalIgnoreCase))
            provided = provided[(eq + 1)..].Trim();
        if (provided.Length == 0)
            return Result.Success(new SmsSignatureCheck(false, "Missing webhook signature."));

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawPayload));
        var isValid =
            FixedTimeEquals(provided.ToLowerInvariant(), Convert.ToHexStringLower(hash))
            || FixedTimeEquals(provided, Convert.ToBase64String(hash));
        return Result.Success(new SmsSignatureCheck(isValid, isValid ? null : "Signature mismatch."));
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public Result<SmsDeliveryUpdate> ParseDeliveryReceipt(string rawPayload)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawPayload);
            if (!TryFirst(doc.RootElement, "results", out var r))
                return Result.Failure<SmsDeliveryUpdate>(new Error("sms.webhook.malformed", "Malformed DLR payload."));

            var parsed = ParseResultEntry(r);
            return parsed is null
                ? Result.Failure<SmsDeliveryUpdate>(new Error("sms.webhook.malformed", "Malformed DLR payload."))
                : Result.Success(parsed);
        }
        catch (JsonException)
        {
            return Result.Failure<SmsDeliveryUpdate>(new Error("sms.webhook.malformed", "Unparseable DLR payload."));
        }
    }

    /// <summary>PULL de estado: <c>GET {BaseUrl}/sms/1/logs?messageId=..&amp;messageId=..</c>. El endpoint de
    /// logs es CONSULTABLE (a diferencia de <c>/sms/1/reports</c>, que consume los reportes al leerlos), así
    /// que sirve para reconciliar el estado final (DELIVERED/REJECTED/…) de mensajes que quedaron en Accepted
    /// por no haber recibido el DLR por webhook. Fail-open: cualquier error de red/parse ⇒ lista vacía (no
    /// se toca ningún mensaje).</summary>
    public async Task<Result<IReadOnlyList<SmsDeliveryUpdate>>> FetchDeliveryReportsAsync(
        IReadOnlyList<string> providerMessageIds,
        CancellationToken ct = default
    )
    {
        var ids = providerMessageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0)
            return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);

        var config = Config;
        var query = string.Join("&", ids.Select(id => "messageId=" + Uri.EscapeDataString(id)));
        var url = config.BaseUrl.TrimEnd('/') + LogsPath + "?limit=" + ids.Count + "&" + query;
        var http = httpClientFactory.CreateClient(nameof(InfobipSmsProvider));

        HttpRequestMessage BuildHttpRequest()
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyInfobipAuth(req, config.Auth.Credential);
            return req;
        }

        try
        {
            var breaker = resilience.GetOrCreate(nameof(InfobipSmsProvider));
            // Request fresco por intento: un HttpRequestMessage no se puede reenviar (vale también para GET).
            using var response = await breaker.ExecuteAsync(
                async token =>
                {
                    using var httpRequest = BuildHttpRequest();
                    return await http.SendAsync(httpRequest, token);
                },
                ct
            );
            var payload = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Infobip logs pull returned {StatusCode} for {Count} id(s).",
                    (int)response.StatusCode,
                    ids.Count
                );
                return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);
            }

            using var doc = JsonDocument.Parse(payload);
            if (
                doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array
            )
                return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);

            var updates = new List<SmsDeliveryUpdate>(results.GetArrayLength());
            foreach (var entry in results.EnumerateArray())
            {
                var parsed = ParseResultEntry(entry);
                if (parsed is not null)
                    updates.Add(parsed);
            }
            return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>(updates);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException)
        {
            logger.LogWarning(ex, "Infobip logs pull failed for {Count} id(s).", ids.Count);
            return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Infobip logs pull returned unparseable payload.");
            return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);
        }
    }

    public Result<SmsInboundMessage> ParseInbound(string rawPayload)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawPayload);
            if (!TryFirst(doc.RootElement, "results", out var r))
                return Result.Failure<SmsInboundMessage>(
                    new Error("sms.webhook.malformed", "Malformed inbound payload.")
                );

            var from = GetString(r, "from");
            var text = GetString(r, "text") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(from))
                return Result.Failure<SmsInboundMessage>(
                    new Error("sms.webhook.malformed", "Malformed inbound payload.")
                );

            var keyword = SmsInboundKeywords.Parse(text);
            var messageId = GetString(r, "messageId") ?? Guid.NewGuid().ToString("N");
            var toCodeLine = SmsCodeLineNumbers.IsCodeLine(Config, GetString(r, "to"));
            return Result.Success(
                new SmsInboundMessage(from!, keyword, text.Trim(), "inbound", messageId, null, null, toCodeLine)
            );
        }
        catch (JsonException)
        {
            return Result.Failure<SmsInboundMessage>(
                new Error("sms.webhook.malformed", "Unparseable inbound payload.")
            );
        }
    }

    private static string BuildUrl(SmsProviderConfig config)
    {
        var path =
            string.IsNullOrWhiteSpace(config.SendPath) || config.SendPath == "/" ? DefaultSendPath : config.SendPath;
        return config.BaseUrl.TrimEnd('/') + "/" + path.TrimStart('/');
    }

    private static StringContent BuildBody(string? sender, string to, string text, string? notifyUrl)
    {
        // notifyUrl/notifyContentType a nivel de mensaje: Infobip empuja el DLR a nuestra URL pública.
        // Si no hay URL pública (dev local), se omite y la reconciliación por pull cubre el estado.
        var message = notifyUrl is null
            ? (object)
                new
                {
                    destinations = new[] { new { to } },
                    from = sender,
                    text,
                }
            : new
            {
                destinations = new[] { new { to } },
                from = sender,
                text,
                notifyUrl,
                notifyContentType = "application/json",
                intermediateReport = true,
            };
        var body = new { messages = new[] { message } };
        return new StringContent(JsonSerializer.Serialize(body, BodyJson), Encoding.UTF8, "application/json");
    }

    /// <summary>URL pública del webhook de estado de Infobip, o null si no se configuró una base pública.</summary>
    private string? NotifyUrl()
    {
        var baseUrl = options.Value.PublicWebhookBaseUrl;
        return string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/') + StatusWebhookPath;
    }

    /// <summary>Mapea el <c>status.groupName</c> de Infobip (envío, DLR o logs — mismo vocabulario) al estado
    /// canónico. Fuente única de verdad para las tres rutas.</summary>
    private static SmsCanonicalStatus MapGroupName(string? groupName) =>
        (groupName ?? string.Empty).ToUpperInvariant() switch
        {
            "DELIVERED" => SmsCanonicalStatus.Delivered,
            "UNDELIVERABLE" => SmsCanonicalStatus.Undeliverable,
            "REJECTED" or "EXPIRED" => SmsCanonicalStatus.Failed,
            _ => SmsCanonicalStatus.Accepted, // PENDING / en tránsito
        };

    /// <summary>Normaliza una entrada de <c>results[]</c> (DLR webhook) o de <c>/sms/1/logs</c> — misma forma
    /// <c>{ messageId, status: { groupName, name } }</c> — al modelo canónico. Null si le falta lo esencial.</summary>
    private static SmsDeliveryUpdate? ParseResultEntry(JsonElement entry)
    {
        var messageId = GetString(entry, "messageId");
        var hasStatus = entry.TryGetProperty("status", out var st);
        var groupName = hasStatus ? GetString(st, "groupName") : null;
        if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(groupName))
            return null;

        var status = MapGroupName(groupName);
        var eventType = (hasStatus ? GetString(st, "name") : null) ?? groupName!;
        var failureReason = hasStatus ? GetString(st, "description") : null;
        var failureCode = status is SmsCanonicalStatus.Failed or SmsCanonicalStatus.Undeliverable ? groupName : null;
        // Precio real del informe: price { pricePerMessage, currency }.
        decimal? price = null;
        string? currency = null;
        if (
            entry.TryGetProperty("price", out var pr)
            && pr.ValueKind == JsonValueKind.Object
            && pr.TryGetProperty("pricePerMessage", out var ppm)
            && ppm.ValueKind == JsonValueKind.Number
        )
        {
            price = ppm.GetDecimal();
            currency = GetString(pr, "currency");
        }
        return new SmsDeliveryUpdate(messageId!, eventType, status, failureCode, failureReason, price, currency);
    }

    /// <summary>Infobip usa el esquema propio <c>Authorization: App {apiKey}</c>.</summary>
    private static void ApplyInfobipAuth(HttpRequestMessage request, string? apiKey) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("App", apiKey ?? string.Empty);

    private static (bool ok, string? messageId, string? groupName) ParseSendResponse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!TryFirst(doc.RootElement, "messages", out var m))
                return (false, null, null);
            var messageId = GetString(m, "messageId");
            var groupName = m.TryGetProperty("status", out var st) ? GetString(st, "groupName") : null;
            return (true, messageId, groupName);
        }
        catch (JsonException)
        {
            return (false, null, null);
        }
    }

    private static bool TryFirst(JsonElement root, string arrayName, out JsonElement first)
    {
        first = default;
        if (
            root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(arrayName, out var arr)
            || arr.ValueKind != JsonValueKind.Array
            || arr.GetArrayLength() == 0
        )
            return false;
        first = arr[0];
        return true;
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string CanonicalError(System.Net.HttpStatusCode status) =>
        (int)status >= 500 ? "providerUnavailable" : "providerRejected";
}
