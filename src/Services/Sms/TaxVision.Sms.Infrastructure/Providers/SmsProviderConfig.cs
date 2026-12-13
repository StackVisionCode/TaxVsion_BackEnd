namespace TaxVision.Sms.Infrastructure.Providers;

/// <summary>Config por proveedor bajo `Sms:Providers:{code}`. Todo dirigido por configuración: agregar
/// un proveedor REST estándar no requiere código nuevo (salvo casos raros que traduce su propio adapter).</summary>
public sealed class SmsProvidersOptions
{
    /// <summary>Se bindea desde la sección `Sms`; el dict vive en `Sms:Providers:{code}`.</summary>
    public const string SectionName = "Sms";

    public Dictionary<string, SmsProviderConfig> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>URL PÚBLICA base a la que el proveedor debe empujar los DLR/estados e inbound (sin path de
    /// proveedor: cada adapter le agrega <c>/sms/webhooks/{code}/status</c> o <c>/inbound</c>). Es la raíz
    /// pública del Gateway/túnel (ej. <c>https://api.midominio.com</c>). Vacía ⇒ no se envía notifyUrl/
    /// StatusCallback al proveedor (útil en dev local donde el proveedor no alcanza localhost: la
    /// reconciliación por pull cubre ese caso). No es secreta.</summary>
    public string? PublicWebhookBaseUrl { get; set; }
}

public sealed class SmsProviderConfig
{
    public string BaseUrl { get; set; } = string.Empty;
    public string SendPath { get; set; } = "/";
    public string HttpMethod { get; set; } = "POST";

    /// <summary>json | form</summary>
    public string BodyFormat { get; set; } = "json";
    public string? SenderId { get; set; }

    /// <summary>CA-05: número aparte solo para códigos; vacío = los códigos salen por <see cref="SenderId"/>.</summary>
    public string? CodesSenderId { get; set; }

    public SmsAuthConfig Auth { get; set; } = new();
    public SmsRequestMap RequestMap { get; set; } = new();
    public SmsResponseMap ResponseMap { get; set; } = new();
    public SmsWebhookConfig Webhook { get; set; } = new();
    public SmsCapabilitiesConfig Capabilities { get; set; } = new();
}

public sealed class SmsAuthConfig
{
    /// <summary>none | basic | bearer | apiKeyHeader</summary>
    public string Type { get; set; } = "none";
    public string? HeaderName { get; set; }
    public string? Credential { get; set; }

    /// <summary>Credencial anterior durante la rotación: solo para verificar firmas (Twilio), nunca para enviar.</summary>
    public string? PreviousCredential { get; set; }
}

public sealed class SmsRequestMap
{
    public string To { get; set; } = "to";
    public string From { get; set; } = "from";
    public string Body { get; set; } = "body";
    public string Media { get; set; } = "media";
}

public sealed class SmsResponseMap
{
    /// <summary>Nombre del campo (top-level) en la respuesta con el id del mensaje del proveedor.</summary>
    public string ProviderMessageIdPath { get; set; } = "id";
}

public sealed class SmsWebhookConfig
{
    public string? Secret { get; set; }

    /// <summary>Secreto anterior durante la rotación (24 h).</summary>
    public string? PreviousSecret { get; set; }
    public string SignatureHeader { get; set; } = "X-Signature";
    public string HmacAlgo { get; set; } = "HMACSHA256";
    public string ProviderMessageIdPath { get; set; } = "messageId";
    public string StatusPath { get; set; } = "status";
    public string? ErrorCodePath { get; set; }
    public string EventTypePath { get; set; } = "eventType";
    public string FromPath { get; set; } = "from";

    /// <summary>CA-05: número nuestro que recibió la respuesta (para distinguir el número de códigos).</summary>
    public string ToPath { get; set; } = "to";
    public string KeywordPath { get; set; } = "text";

    /// <summary>Mapea el valor de estado del proveedor → canónico (accepted/delivered/failed/undeliverable).</summary>
    public Dictionary<string, string> StatusMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SmsCapabilitiesConfig
{
    public bool SupportsDeliveryReceipts { get; set; } = true;
    public bool SupportsInbound { get; set; } = true;
    public bool SupportsBulkSend { get; set; }
    public int MaxBatchSize { get; set; } = 1;
    public bool SupportsMedia { get; set; }
    public bool SupportsMultipleMedia { get; set; }
    public int MaxMediaItems { get; set; } = 1;
    public long MaxMediaSizeBytes { get; set; }
    public List<string> AllowedMediaTypes { get; set; } = [];
}
