using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Domain.Webhooks;

/// <summary>
/// Registro append-only de un evento entrante del provider. Único por
/// <c>(ProviderCode, ProviderEventId)</c> — el dedupe real lo garantiza el unique index en
/// Infrastructure (guardrail: la factory no consulta la BD); un segundo intento de insertar
/// el mismo evento falla con <c>ConflictException</c> y el caller lo trata como duplicado.
/// No hereda <see cref="TenantEntity"/>: el tenant no siempre se conoce al recibir el
/// webhook — se resuelve después, vía el <see cref="SaaSPayments.SaaSPayment"/> relacionado
/// (§42 del diseño).
/// </summary>
public sealed class WebhookEvent : BaseEntity
{
    public PaymentProviderCode ProviderCode { get; private set; }
    public string ProviderEventId { get; private set; } = default!;
    public string EventType { get; private set; } = default!;
    public DateTime ReceivedAtUtc { get; private set; }
    public string RawPayload { get; private set; } = default!;
    public string SignatureHeader { get; private set; } = default!;
    public WebhookEventStatus Status { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public string? ProcessingError { get; private set; }
    public Guid? RelatedSaaSPaymentId { get; private set; }

    /// <summary>Última petición de reproceso del operador ("reprocess:&lt;Idempotency-Key&gt;").</summary>
    public string? LastOperatorActionKey { get; private set; }

    public const int OperatorActionKeyMaxLength = 64;

    private WebhookEvent() { }

    public static Result<WebhookEvent> Receive(
        PaymentProviderCode providerCode,
        string providerEventId,
        string eventType,
        string rawPayload,
        string signatureHeader,
        DateTime nowUtc
    )
    {
        if (string.IsNullOrWhiteSpace(providerEventId))
            return Result.Failure<WebhookEvent>(
                new Error("WebhookEvent.InvalidProviderEventId", "ProviderEventId is required.")
            );

        if (string.IsNullOrWhiteSpace(eventType))
            return Result.Failure<WebhookEvent>(new Error("WebhookEvent.InvalidEventType", "EventType is required."));

        return Result.Success(
            new WebhookEvent
            {
                ProviderCode = providerCode,
                ProviderEventId = providerEventId,
                EventType = eventType,
                ReceivedAtUtc = nowUtc,
                RawPayload = rawPayload,
                SignatureHeader = signatureHeader,
                Status = WebhookEventStatus.Received,
            }
        );
    }

    /// <summary>
    /// Un evento en estado terminal ya fue resuelto: reintentos posteriores del provider son
    /// duplicados que deben descartarse. Los NO terminales (Received/Processing/Failed) quedaron a
    /// medias — un fallo transitorio a mitad de proceso — y una nueva entrega debe re-procesarlos.
    /// </summary>
    public bool IsTerminal =>
        Status
            is WebhookEventStatus.Applied
                or WebhookEventStatus.Rejected
                or WebhookEventStatus.Duplicate
                or WebhookEventStatus.Stale
                or WebhookEventStatus.NeedsReview;

    // F2-03 (CP-12, D-41): marca del cuerpo ya borrado y estados sin reproceso ni revisión pendiente.
    public const string RedactedPayload = "{\"redacted\":true}";
    public static readonly WebhookEventStatus[] RedactableStatuses =
    [
        WebhookEventStatus.Applied,
        WebhookEventStatus.Duplicate,
        WebhookEventStatus.Stale,
    ];

    /// <summary>Borra el cuerpo crudo y la firma de un aviso ya resuelto; quedan id, tipo, estado y fechas.</summary>
    public Result RedactPayload()
    {
        if (!RedactableStatuses.Contains(Status))
            return Result.Failure(
                new Error("WebhookEvent.NotRedactable", $"A webhook in {Status} keeps its payload for review.")
            );

        RawPayload = RedactedPayload;
        SignatureHeader = string.Empty;
        return Result.Success();
    }

    public Result MarkProcessing(DateTime nowUtc)
    {
        if (Status != WebhookEventStatus.Received)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot process from {Status}."));

        Status = WebhookEventStatus.Processing;
        return Result.Success();
    }

    /// <summary>
    /// Re-conduce a Processing un evento NO terminal ante una entrega repetida del provider: la fila
    /// se insertó (idempotencia por unique index) pero un fallo transitorio la dejó sin aplicar. El
    /// re-proceso es idempotente a nivel de SaaSPayment (la transición del pago y el MarkApplied
    /// viven en el mismo commit, así que si no se aplicó, el pago sigue en su estado previo). Los
    /// estados terminales nunca llegan acá — el caller los corta antes con <see cref="IsTerminal"/>.
    /// </summary>
    public Result MarkReprocessing(DateTime nowUtc)
    {
        if (IsTerminal)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot reprocess from {Status}."));

        Status = WebhookEventStatus.Processing;
        ProcessingError = null;
        return Result.Success();
    }

    /// <summary>
    /// Reproceso pedido por un operador: un evento fallido o rechazado vuelve a Processing para correr otra vez el
    /// payload guardado (su firma se verificó al recibirlo). Devuelve false si es la misma petición repetida.
    /// </summary>
    public Result<bool> PrepareOperatorReprocess(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Trim().Length > OperatorActionKeyMaxLength)
            return Result.Failure<bool>(
                new Error(
                    "WebhookEvent.InvalidIdempotencyKey",
                    $"Idempotency-Key is required and must be at most {OperatorActionKeyMaxLength} characters."
                )
            );

        var key = $"reprocess:{idempotencyKey.Trim()}";
        if (LastOperatorActionKey == key)
            return Result.Success(false);

        if (Status is not (WebhookEventStatus.Failed or WebhookEventStatus.Rejected))
            return Result.Failure<bool>(
                new Error(
                    "WebhookEvent.NotReprocessable",
                    $"Only a failed or rejected webhook can be reprocessed ({Status})."
                )
            );

        Status = WebhookEventStatus.Processing;
        ProcessingError = null;
        ProcessedAtUtc = null;
        LastOperatorActionKey = key;
        return Result.Success(true);
    }

    public Result MarkApplied(Guid? relatedSaaSPaymentId, DateTime nowUtc)
    {
        if (Status != WebhookEventStatus.Processing)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot apply from {Status}."));

        Status = WebhookEventStatus.Applied;
        RelatedSaaSPaymentId = relatedSaaSPaymentId;
        ProcessedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result MarkRejected(string reason, DateTime nowUtc)
    {
        if (Status is WebhookEventStatus.Applied or WebhookEventStatus.Duplicate)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot reject from {Status}."));

        Status = WebhookEventStatus.Rejected;
        ProcessingError = reason;
        ProcessedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result MarkFailed(string error, DateTime nowUtc)
    {
        if (Status is WebhookEventStatus.Applied or WebhookEventStatus.Duplicate)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot fail from {Status}."));

        Status = WebhookEventStatus.Failed;
        ProcessingError = error;
        ProcessedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Éxito del proveedor que no se aplica al pago y queda para revisión manual. Terminal: una
    /// nueva entrega no lo reprocesa ni lo duplica.</summary>
    public Result MarkNeedsReview(Guid? relatedSaaSPaymentId, string reason, DateTime nowUtc)
    {
        if (Status != WebhookEventStatus.Processing)
            return Result.Failure(
                new Error("WebhookEvent.InvalidTransition", $"Cannot mark needs review from {Status}.")
            );

        Status = WebhookEventStatus.NeedsReview;
        RelatedSaaSPaymentId = relatedSaaSPaymentId;
        ProcessingError = reason;
        ProcessedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result MarkStale(Guid? relatedSaaSPaymentId, string reason, DateTime nowUtc)
    {
        if (Status != WebhookEventStatus.Processing)
            return Result.Failure(new Error("WebhookEvent.InvalidTransition", $"Cannot mark stale from {Status}."));

        Status = WebhookEventStatus.Stale;
        RelatedSaaSPaymentId = relatedSaaSPaymentId;
        ProcessingError = reason;
        ProcessedAtUtc = nowUtc;
        return Result.Success();
    }
}
