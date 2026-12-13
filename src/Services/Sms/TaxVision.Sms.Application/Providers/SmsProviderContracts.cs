namespace TaxVision.Sms.Application.Providers;

/// <summary>Matriz declarativa de capacidades del proveedor, consultada ANTES de despachar.</summary>
public sealed record SmsProviderCapabilities
{
    public required bool SupportsDeliveryReceipts { get; init; }
    public required bool SupportsInbound { get; init; }
    public required bool SupportsBulkSend { get; init; }
    public required int MaxBatchSize { get; init; }

    /// <summary>El proveedor expone una API de CONSULTA de estado (pull) por id de mensaje — no solo el
    /// push por webhook. Habilita la reconciliación proactiva (backstop de DLRs perdidos y único camino
    /// cuando el proveedor no puede alcanzar el webhook, p. ej. en dev local). Default <c>false</c>:
    /// un adapter sin pull no participa de la reconciliación (no rompe nada).</summary>
    public bool SupportsStatusPull { get; init; }

    public required bool SupportsMedia { get; init; }
    public required bool SupportsMultipleMedia { get; init; }
    public required int MaxMediaItems { get; init; }
    public required long MaxMediaSizeBytes { get; init; }

    /// <summary>MIME types soportados; vacío = sin restricción específica del adapter.</summary>
    public required IReadOnlySet<string> AllowedMediaTypes { get; init; }
}

/// <summary>Media canónica de un envío (referencia, nunca bytes).</summary>
public sealed record SmsMediaPayload(string Url, string ContentType, string? FileName, long? SizeBytes);

/// <summary>Request canónico interno que el adapter transforma al formato de su proveedor.</summary>
public sealed record SmsSendRequest(
    Guid TenantId,
    Guid CustomerId,
    string To,
    string Body,
    IReadOnlyList<SmsMediaPayload> Media,
    string CorrelationId,
    string IdempotencyKey,
    string? SourceContext,
    // CA-05: remitente pedido (número de códigos); null = el remitente del proveedor.
    string? SenderId = null
);

/// <summary>Resultado de un envío. <see cref="ProviderMessageId"/> liga el DLR posterior con este envío.</summary>
public sealed record SmsSendResult(bool Accepted, string? ProviderMessageId, string? ErrorCode, string? ErrorMessage);

/// <summary>Códigos canónicos de rechazo que el adapter traduce desde el código propio del proveedor.</summary>
public static class SmsSendFailure
{
    /// <summary>El carrier ya bloqueó el número por STOP (p. ej. Twilio 21610).</summary>
    public const string RecipientOptedOut = "recipientOptedOut";

    /// <summary>Timeout después de enviar la petición: no se sabe si salió. Corta el failover.</summary>
    public const string OutcomeUnknown = "sms.providerOutcomeUnknown";
}

/// <summary>Resultado de verificar la firma del webhook.</summary>
public sealed record SmsSignatureCheck(bool IsValid, string? Reason);

/// <summary>Estados canónicos a los que un adapter mapea el estado externo del proveedor.</summary>
public enum SmsCanonicalStatus
{
    Accepted,
    Delivered,
    Failed,
    Undeliverable,
}

/// <summary>DLR/estado del proveedor ya normalizado. <see cref="Price"/>: precio real si el proveedor lo manda.</summary>
public sealed record SmsDeliveryUpdate(
    string ProviderMessageId,
    string EventType,
    SmsCanonicalStatus Status,
    string? FailureCode,
    string? FailureReason,
    decimal? Price = null,
    string? PriceCurrency = null
);

/// <summary>Palabras clave de opt-out estándar.</summary>
public enum SmsInboundKeyword
{
    Stop,
    Start,
    Help,
    Unknown,
}

/// <summary>Los adaptadores clasifican el texto entrante con el parser único del dominio.</summary>
public static class SmsInboundKeywords
{
    public static SmsInboundKeyword Parse(string? body) =>
        TaxVision.Sms.Domain.Consent.SmsKeywordParser.Parse(body) switch
        {
            TaxVision.Sms.Domain.Consent.SmsKeyword.Stop => SmsInboundKeyword.Stop,
            TaxVision.Sms.Domain.Consent.SmsKeyword.Start => SmsInboundKeyword.Start,
            TaxVision.Sms.Domain.Consent.SmsKeyword.Help => SmsInboundKeyword.Help,
            _ => SmsInboundKeyword.Unknown,
        };
}

/// <summary>Mensaje inbound del proveedor ya normalizado (STOP/START/HELP). El teléfono viene del
/// proveedor; el adapter puede incluir hints de tenant/customer si el proveedor los devuelve (metadata).</summary>
public sealed record SmsInboundMessage(
    string FromPhone,
    SmsInboundKeyword Keyword,
    string RawKeyword,
    string EventType,
    string ProviderMessageId,
    Guid? TenantIdHint,
    Guid? CustomerIdHint,
    // CA-05: la respuesta llegó al número de códigos, no al compartido.
    bool ToCodeLine = false
);
