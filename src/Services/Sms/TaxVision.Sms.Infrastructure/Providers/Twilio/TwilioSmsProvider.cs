using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Resilience;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using TaxVision.Sms.Application.Providers;

namespace TaxVision.Sms.Infrastructure.Providers.Twilio;

/// <summary>
/// Adapter de <b>Twilio</b> (https://www.twilio.com/docs). Particularidades vs los otros adapters:
/// <list type="bullet">
///   <item>Auth HTTP Basic con <c>base64(AccountSid:AuthToken)</c>. Se toma
///   <see cref="SmsAuthConfig.Credential"/> como el par ya unido <c>"AccountSid:AuthToken"</c>
///   (secreto por env). El AccountSid también arma la URL <c>/2010-04-01/Accounts/{sid}/Messages.json</c>.</item>
///   <item>Body de envío <b>form-urlencoded</b> (<c>To</c>, <c>From</c>, <c>Body</c>, y <c>MediaUrl</c>
///   repetido para MMS). Respuesta JSON: <c>sid</c>, <c>status</c>, <c>error_code</c>.</item>
///   <item>Soporta <b>MMS</b> (media) — a diferencia de Infobip/Textmaxx.</item>
///   <item>DLR e inbound llegan como <b>form-urlencoded</b> (<c>MessageSid</c>/<c>MessageStatus</c>;
///   <c>From</c>/<c>Body</c>) al StatusCallback / número.</item>
///   <item>Firma de webhook <b>X-Twilio-Signature</b>: <c>base64(HMAC-SHA1(authToken, url + params ordenados))</c>
///   — por eso necesita la URL pública del request (la pasa el controller).</item>
/// </list>
/// Config en <c>Sms:Providers:twilio</c>: <c>BaseUrl</c> (default api.twilio.com), <c>SenderId</c> (el número
/// From o un Messaging Service Sid), <c>Auth.Credential="AccountSid:AuthToken"</c> por env.
/// </summary>
[SmsProvider(ProviderCode)]
public sealed class TwilioSmsProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<SmsProvidersOptions> options,
    HttpResiliencePipelineRegistry resilience,
    ILogger<TwilioSmsProvider> logger
) : ISmsProvider
{
    public const string ProviderCode = "twilio";
    private const string DefaultBaseUrl = "https://api.twilio.com";
    private const string StatusWebhookPath = "/sms/webhooks/twilio/status";

    public string Code => ProviderCode;

    private SmsProviderConfig Config =>
        options.Value.Providers.TryGetValue(ProviderCode, out var cfg)
            ? cfg
            : throw new InvalidOperationException($"Sms:Providers:{ProviderCode} is not configured.");

    /// <summary>Capacidades reales de Twilio: DLR (StatusCallback) + inbound (MO), MMS (media), sin bulk nativo.</summary>
    public SmsProviderCapabilities Capabilities { get; } =
        new()
        {
            SupportsDeliveryReceipts = true,
            SupportsInbound = true,
            SupportsBulkSend = false,
            SupportsStatusPull = true, // Twilio expone GET /Messages/{sid}.json (estado por sid).
            MaxBatchSize = 1,
            SupportsMedia = true,
            SupportsMultipleMedia = true,
            MaxMediaItems = 10,
            MaxMediaSizeBytes = 5_242_880, // ~5 MB por item (límite MMS de Twilio)
            AllowedMediaTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };

    public async Task<Result<SmsSendResult>> SendAsync(SmsSendRequest request, CancellationToken ct = default)
    {
        var config = Config;
        var (accountSid, _) = SplitCredential(config.Auth.Credential);
        if (string.IsNullOrWhiteSpace(accountSid))
            return Result.Success(
                new SmsSendResult(false, null, "providerRejected", "Twilio AccountSid is not configured.")
            );

        var http = httpClientFactory.CreateClient(nameof(TwilioSmsProvider));

        // Request fresco por intento: un HttpRequestMessage (y su HttpContent) solo se envía una vez;
        // reusarlo entre reintentos lanza "The request message was already sent".
        HttpRequestMessage BuildHttpRequest()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, BuildUrl(config, accountSid))
            {
                Content = BuildForm(config, request, StatusCallbackUrl()),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(config.Auth.Credential ?? string.Empty))
            );
            return req;
        }

        try
        {
            var breaker = resilience.GetOrCreateWithoutRetry(nameof(TwilioSmsProvider));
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
                var (code, message) = ParseError(payload);
                logger.LogWarning(
                    "Twilio returned {StatusCode} for {To} (code {Code}).",
                    (int)response.StatusCode,
                    request.To,
                    code
                );
                return Result.Success(
                    new SmsSendResult(
                        false,
                        null,
                        MapSendError(code) ?? CanonicalError(response.StatusCode),
                        message ?? payload
                    )
                );
            }

            var (sid, status, errorCode) = ParseSendResponse(payload);
            var rejected =
                errorCode is not null
                || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "undelivered", StringComparison.OrdinalIgnoreCase);
            if (rejected)
                return Result.Success(
                    new SmsSendResult(false, sid, MapSendError(errorCode) ?? "providerRejected", status)
                );

            return Result.Success(new SmsSendResult(true, sid ?? Guid.NewGuid().ToString("N"), null, null));
        }
        catch (Exception ex) when (SmsSendHttp.IsOutcomeUnknown(ex))
        {
            // La petición pudo llegar al proveedor: resultado desconocido, sin failover.
            logger.LogWarning(ex, "Twilio timed out or lost the connection for {To}; outcome unknown.", request.To);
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
            logger.LogWarning(ex, "Twilio request failed for {To}.", request.To);
            return Result.Success(new SmsSendResult(false, null, "providerUnavailable", "Could not reach Twilio."));
        }
    }

    public async Task<Result<IReadOnlyList<SmsSendResult>>> SendBatchAsync(
        IReadOnlyList<SmsSendRequest> requests,
        CancellationToken ct = default
    )
    {
        var results = new List<SmsSendResult>(requests.Count);
        foreach (var r in requests)
            results.Add((await SendAsync(r, ct)).Value);
        return Result.Success<IReadOnlyList<SmsSendResult>>(results);
    }

    /// <summary>Valida la firma real de Twilio: <c>base64(HMAC-SHA1(authToken, url + Σ(key+value) ordenados))</c>.
    /// El authToken sale de la credencial del propio adapter (parte tras ':'), no del webhook secret genérico.</summary>
    public Result<SmsSignatureCheck> VerifySignature(
        string rawPayload,
        string signatureHeader,
        string secret,
        string requestUrl = ""
    )
    {
        var (_, authToken) = SplitCredential(Config.Auth.Credential);
        if (string.IsNullOrEmpty(authToken))
            return Result.Success(new SmsSignatureCheck(false, "No Twilio auth token configured."));
        if (string.IsNullOrWhiteSpace(requestUrl))
            return Result.Success(
                new SmsSignatureCheck(false, "Twilio signature validation requires the request URL.")
            );

        var form = ParseForm(rawPayload);
        var data = new StringBuilder(requestUrl);
        foreach (var kv in form.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            data.Append(kv.Key);
            data.Append(kv.Value);
        }

        // Durante la rotación (24 h) también vale la firma con el token anterior.
        var (_, previousToken) = SplitCredential(Config.Auth.PreviousCredential);
        var isValid =
            SignedWith(authToken, data.ToString(), signatureHeader)
            || (previousToken.Length > 0 && SignedWith(previousToken, data.ToString(), signatureHeader));
        return Result.Success(new SmsSignatureCheck(isValid, isValid ? null : "Signature mismatch."));
    }

    private static bool SignedWith(string authToken, string data, string? signatureHeader)
    {
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(authToken));
        var computed = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(data)));
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computed),
            Encoding.UTF8.GetBytes(signatureHeader ?? string.Empty)
        );
    }

    public Result<SmsDeliveryUpdate> ParseDeliveryReceipt(string rawPayload)
    {
        var form = ParseForm(rawPayload);
        var messageSid = form.GetValueOrDefault("MessageSid") ?? form.GetValueOrDefault("SmsSid");
        var rawStatus = form.GetValueOrDefault("MessageStatus") ?? form.GetValueOrDefault("SmsStatus");
        if (string.IsNullOrWhiteSpace(messageSid) || string.IsNullOrWhiteSpace(rawStatus))
            return Result.Failure<SmsDeliveryUpdate>(
                new Error("sms.webhook.malformed", "Malformed Twilio DLR payload.")
            );

        var status = MapStatus(rawStatus);
        var errorCode = form.GetValueOrDefault("ErrorCode");
        // El StatusCallback rara vez trae precio; si lo trae, se guarda como coste real.
        var price = ParsePrice(form.GetValueOrDefault("Price"));
        return Result.Success(
            new SmsDeliveryUpdate(
                messageSid!,
                rawStatus!,
                status,
                errorCode,
                null,
                price,
                form.GetValueOrDefault("PriceUnit")
            )
        );
    }

    /// <summary>PULL de estado: <c>GET /2010-04-01/Accounts/{sid}/Messages/{messageSid}.json</c> por mensaje
    /// (Twilio no tiene fetch por lote de ids). Devuelve el estado actual de cada sid consultado. Backstop del
    /// StatusCallback (webhook) para reconciliar cuando el DLR no llegó. Fail-open por mensaje: un error en uno
    /// no aborta el resto.</summary>
    public async Task<Result<IReadOnlyList<SmsDeliveryUpdate>>> FetchDeliveryReportsAsync(
        IReadOnlyList<string> providerMessageIds,
        CancellationToken ct = default
    )
    {
        var config = Config;
        var (accountSid, _) = SplitCredential(config.Auth.Credential);
        var ids = providerMessageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (string.IsNullOrWhiteSpace(accountSid) || ids.Count == 0)
            return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>([]);

        var baseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? DefaultBaseUrl : config.BaseUrl;
        var http = httpClientFactory.CreateClient(nameof(TwilioSmsProvider));
        var breaker = resilience.GetOrCreate(nameof(TwilioSmsProvider));
        var basicAuth = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(config.Auth.Credential ?? string.Empty))
        );

        var updates = new List<SmsDeliveryUpdate>(ids.Count);
        foreach (var sid in ids)
        {
            var url =
                $"{baseUrl.TrimEnd('/')}/2010-04-01/Accounts/{accountSid}/Messages/{Uri.EscapeDataString(sid)}.json";
            try
            {
                // Request fresco por intento (un HttpRequestMessage no se reenvía, también para GET).
                using var response = await breaker.ExecuteAsync(
                    async token =>
                    {
                        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, url)
                        {
                            Headers = { Authorization = basicAuth },
                        };
                        return await http.SendAsync(httpRequest, token);
                    },
                    ct
                );
                if (!response.IsSuccessStatusCode)
                    continue;
                var payload = await response.Content.ReadAsStringAsync(ct);
                var (fetchedSid, rawStatus, errorCode) = ParseSendResponse(payload);
                var effectiveSid = fetchedSid ?? sid;
                if (string.IsNullOrWhiteSpace(rawStatus))
                    continue;
                var (price, priceUnit) = ParsePriceFromResource(payload);
                updates.Add(
                    new SmsDeliveryUpdate(
                        effectiveSid,
                        rawStatus!,
                        MapStatus(rawStatus),
                        errorCode,
                        null,
                        price,
                        priceUnit
                    )
                );
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException)
            {
                logger.LogWarning(ex, "Twilio status pull failed for {Sid}.", sid);
            }
        }
        return Result.Success<IReadOnlyList<SmsDeliveryUpdate>>(updates);
    }

    /// <summary>Mapea el status de Twilio (envío/DLR/fetch — mismo vocabulario) al canónico. Fuente única.</summary>
    private static SmsCanonicalStatus MapStatus(string? rawStatus) =>
        (rawStatus ?? string.Empty).ToLowerInvariant() switch
        {
            "delivered" => SmsCanonicalStatus.Delivered,
            "undelivered" => SmsCanonicalStatus.Undeliverable,
            "failed" => SmsCanonicalStatus.Failed,
            _ => SmsCanonicalStatus.Accepted, // queued / sending / sent / accepted
        };

    public Result<SmsInboundMessage> ParseInbound(string rawPayload)
    {
        var form = ParseForm(rawPayload);
        var from = form.GetValueOrDefault("From");
        var text = form.GetValueOrDefault("Body") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(from))
            return Result.Failure<SmsInboundMessage>(
                new Error("sms.webhook.malformed", "Malformed Twilio inbound payload.")
            );

        var keyword = SmsInboundKeywords.Parse(text);
        var messageSid =
            form.GetValueOrDefault("MessageSid") ?? form.GetValueOrDefault("SmsSid") ?? Guid.NewGuid().ToString("N");
        var toCodeLine = SmsCodeLineNumbers.IsCodeLine(Config, form.GetValueOrDefault("To"));
        return Result.Success(
            new SmsInboundMessage(from!, keyword, text.Trim(), "inbound", messageSid, null, null, toCodeLine)
        );
    }

    private static string BuildUrl(SmsProviderConfig config, string accountSid)
    {
        var baseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? DefaultBaseUrl : config.BaseUrl;
        return $"{baseUrl.TrimEnd('/')}/2010-04-01/Accounts/{accountSid}/Messages.json";
    }

    private static FormUrlEncodedContent BuildForm(
        SmsProviderConfig config,
        SmsSendRequest request,
        string? statusCallback
    )
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("To", request.To),
            new("From", SmsCodeLineNumbers.SenderFor(config, request) ?? string.Empty),
            new("Body", request.Body),
        };
        // StatusCallback: Twilio POSTea el DLR a nuestra URL pública. Sin base pública (dev local) se omite
        // y la reconciliación por pull cubre el estado.
        if (statusCallback is not null)
            fields.Add(new KeyValuePair<string, string>("StatusCallback", statusCallback));
        foreach (var media in request.Media)
            fields.Add(new KeyValuePair<string, string>("MediaUrl", media.Url)); // MMS: MediaUrl repetido
        return new FormUrlEncodedContent(fields);
    }

    /// <summary>URL pública del webhook de estado de Twilio, o null si no se configuró una base pública.</summary>
    private string? StatusCallbackUrl()
    {
        var baseUrl = options.Value.PublicWebhookBaseUrl;
        return string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/') + StatusWebhookPath;
    }

    private static (string sid, string token) SplitCredential(string? credential)
    {
        var value = credential ?? string.Empty;
        var idx = value.IndexOf(':');
        return idx < 0 ? (value, string.Empty) : (value[..idx], value[(idx + 1)..]);
    }

    // 21610 = destinatario dado de baja (STOP en el carrier).
    private static string? MapSendError(string? code) => code == "21610" ? SmsSendFailure.RecipientOptedOut : code;

    private static (string? sid, string? status, string? errorCode) ParseSendResponse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var sid = GetString(root, "sid");
            var status = GetString(root, "status");
            var errorCode =
                root.TryGetProperty("error_code", out var ec)
                && ec.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                    ? ec.ToString()
                    : null;
            return (sid, status, errorCode);
        }
        catch (JsonException)
        {
            return (null, null, null);
        }
    }

    /// <summary>Precio del recurso Message (<c>price</c>, negativo, y <c>price_unit</c>); null mientras no se conoce.</summary>
    private static (decimal? price, string? unit) ParsePriceFromResource(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            return (ParsePrice(GetString(root, "price")), GetString(root, "price_unit"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static decimal? ParsePrice(string? raw) =>
        decimal.TryParse(
            raw,
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;

    private static (string? code, string? message) ParseError(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var code =
                root.TryGetProperty("code", out var c)
                && c.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                    ? c.ToString()
                    : null;
            return (code, GetString(root, "message"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Parsea un body <c>application/x-www-form-urlencoded</c> a pares clave→valor decodificados.</summary>
    private static Dictionary<string, string> ParseForm(string body)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(body))
            return result;
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = idx < 0 ? pair : pair[..idx];
            var value = idx < 0 ? string.Empty : pair[(idx + 1)..];
            result[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    private static string CanonicalError(System.Net.HttpStatusCode status) =>
        (int)status >= 500 ? "providerUnavailable" : "providerRejected";
}
