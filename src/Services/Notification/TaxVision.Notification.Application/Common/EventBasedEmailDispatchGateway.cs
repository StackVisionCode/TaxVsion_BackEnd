using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Common;

/// <summary>
/// Implementación event-based del <see cref="IEmailDispatchGateway"/> — persiste el
/// <see cref="NotificationLog"/> con su <see cref="NotificationDispatchAttempt"/> y después publica
/// <see cref="NotificationsEmailSendRequestedIntegrationEvent"/> hacia Postmaster en la misma
/// transacción (outbox transaccional garantiza al-menos-una-vez). Postmaster despacha material y
/// devuelve el resultado por 5 callbacks (<c>succeeded / failed / bounced / suppressed /
/// provider_not_configured</c>) — ver <c>PostmasterEmail*Consumer</c>.
/// </summary>
/// <remarks>
/// Se registra bajo el feature flag <c>Notification:UsePostmasterDispatch</c>, que es <c>true</c>
/// por default (Postmaster tiene consumidor real y estable). Retirar
/// <see cref="InProcessEmailDispatchGateway"/> junto con el flag mismo queda como trabajo futuro,
/// condicionado a confianza operacional real en un despliegue en producción.
/// </remarks>
public sealed class EventBasedEmailDispatchGateway(
    IIntegrationEventPublisher publisher,
    INotificationLogRepository logRepository,
    IUnitOfWork unitOfWork,
    NotificationDeliveryGate deliveryGate,
    ILogger<EventBasedEmailDispatchGateway> logger,
    IOfficeReplyToResolver? officeReplyTo = null
) : IEmailDispatchGateway
{
    // Cola propia de Postmaster (Postmaster.Api/Program.cs): recibe igual lo que llega por el fanout.
    public const string PostmasterQueue = "postmaster-events";

    private const string SystemBrandedPolicy = "SystemBranded";

    /// <summary>
    /// Tope total (bytes decodificados) de <see cref="EmailDispatchRequest.InlineAttachments"/>. Van
    /// dentro del evento, o sea en la outbox y en la cola: un .ics pesa 1–2 KB, así que superar esto es
    /// un error del consumer, no un caso de uso.
    /// </summary>
    public const int MaxInlineAttachmentBytes = 256 * 1024;

    public async Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
    {
        if (InlineAttachmentsTooLarge(request, out var inlineBytes))
        {
            logger.LogError(
                "EventBasedEmailDispatchGateway rejected request for template {TemplateKey}: inline attachments weigh {Bytes} bytes (max {Max}).",
                request.TemplateKey,
                inlineBytes,
                MaxInlineAttachmentBytes
            );
            return new EmailDispatchResult(
                Guid.Empty,
                Guid.Empty,
                NotificationDispatchAttemptStatus.Failed,
                ProviderMessageId: null,
                Error: $"Inline attachments exceed {MaxInlineAttachmentBytes / 1024} KB."
            );
        }

        // Gate de entrega del staff (inactivo + preferencia de correo); los externos no traen usuario.
        if (
            request is { RecipientUserId: { } recipientUserId, Category: { } category }
            && !await deliveryGate.IsAllowedAsync(
                request.TenantId,
                recipientUserId,
                category,
                NotificationChannel.Email,
                request.NotificationKind ?? request.TemplateKey,
                ct
            )
        )
            return new EmailDispatchResult(
                Guid.Empty,
                Guid.Empty,
                NotificationDispatchAttemptStatus.Suppressed,
                ProviderMessageId: null,
                Error: null
            );

        // Idempotencia real (bug encontrado en la verificación E2E de PayFlow): si Wolverine
        // reintenta el consumer que invoca este gateway, sin este chequeo se creaba un
        // NotificationLog/attempt nuevo -- y un segundo correo real -- por cada reintento, pese a
        // que el IdempotencyKey publicado hacia Postmaster ya era estable (ver comentario más abajo).
        // Buscar por RelatedEventId es lo mismo que exige ese IdempotencyKey: estable entre
        // reintentos porque viene del evento de dominio original, no de un Guid recién generado.
        if (request.RelatedEventId is { } relatedEventId)
        {
            // El destinatario es parte de la clave: un evento con fan-out a varios firmantes (mismo
            // evento+plantilla, distinto correo) NO es un reintento y no debe deduparse.
            var existing = await logRepository.GetByRelatedEventIdAsync(
                request.TenantId,
                relatedEventId,
                request.TemplateKey,
                request.To,
                ct
            );
            if (existing is not null)
            {
                var lastAttempt = existing.Attempts.OrderByDescending(a => a.QueuedAtUtc).FirstOrDefault();
                logger.LogInformation(
                    "Email {TemplateKey} for tenant {TenantId} already queued for event {RelatedEventId} (log {LogId}); skipping duplicate dispatch.",
                    request.TemplateKey,
                    request.TenantId,
                    relatedEventId,
                    existing.Id
                );
                return new EmailDispatchResult(
                    existing.Id,
                    lastAttempt?.Id ?? Guid.Empty,
                    lastAttempt?.Status ?? NotificationDispatchAttemptStatus.Queued,
                    lastAttempt?.ProviderMessageId,
                    Error: null
                );
            }
        }

        var recipient = NotificationRecipient.ForEmail(request.To);
        var logCreation = recipient.IsFailure
            ? Result.Failure<NotificationLog>(recipient.Error)
            : NotificationLog.Create(
                request.TenantId,
                NotificationChannel.Email,
                recipient.Value,
                SensitiveNotificationContent.ForStorage(request.TemplateKey, request.Subject),
                request.TemplateKey,
                request.RelatedEventId,
                request.CorrelationId,
                renderedTemplateVersion: request.RenderedTemplateVersion,
                renderedLayoutVersion: request.RenderedLayoutVersion
            );
        if (logCreation.IsFailure)
        {
            logger.LogError(
                "EventBasedEmailDispatchGateway rejected request for template {TemplateKey}: {Error}",
                request.TemplateKey,
                logCreation.Error.Message
            );
            return new EmailDispatchResult(
                Guid.Empty,
                Guid.Empty,
                NotificationDispatchAttemptStatus.Failed,
                ProviderMessageId: null,
                Error: logCreation.Error.Message
            );
        }

        var log = logCreation.Value;
        log.RecordDispatchEvidence(request.SenderPolicy, request.BrandVersion, EvidenceJson(request.EvidenceVariables));
        var attempt = log.AddDispatchAttempt(NotificationChannel.Email);
        await logRepository.AddAsync(log, ct);

        // El log queda en estado Pending y el attempt en Queued hasta que Postmaster devuelva
        // el callback. Nunca invocamos MarkSent aquí — solo el consumer de succeeded lo hará.
        //
        // El chequeo de arriba (GetByRelatedEventIdAsync) ya cubrió el caso "hay un log de un
        // intento anterior para este mismo evento" -- llegar hasta acá significa que este es el
        // primer intento. RelatedEventId sigue siendo la base preferida del IdempotencyKey (en vez
        // de log.Id/attempt.Id recién generados) como defensa en profundidad: si dos réplicas
        // llegaran a correr esta creación en paralelo para el mismo evento (carrera que el chequeo
        // de arriba no cierra del todo, al no tener lock), SqlIdempotencyGuard (Postmaster) todavía
        // puede dedupear el envío real porque ambas calcularían la MISMA key.
        // Clave por-destinatario: si cayera a RelatedEventId solo, Postmaster (SqlIdempotencyGuard, que
        // reserva por TenantId+IdempotencyKey) volvería a colapsar los correos de un fan-out multi-firmante.
        var idempotencyKey =
            request.IdempotencyKey
            ?? (
                request.RelatedEventId is { } eventKey
                    ? $"{eventKey:N}:{request.To.ToLowerInvariant()}"
                    : $"{log.Id:N}:{attempt.Id:N}"
            );
        var replyTo = await ReplyToAsync(request, ct);
        var evt = new NotificationsEmailSendRequestedIntegrationEvent
        {
            TenantId = request.TenantId,
            CorrelationId = request.CorrelationId ?? string.Empty,
            NotificationLogId = log.Id,
            DispatchAttemptId = attempt.Id,
            IdempotencyKey = idempotencyKey,
            To = request.To,
            Subject = request.Subject,
            HtmlBody = request.HtmlBody,
            TextBody = request.TextBody,
            TemplateKey = request.TemplateKey,
            RequiredProviderScope = request.Scope.ToString(),
            LogoScope = request.Scope.ToString(),
            Stream = request.Stream.ToString(),
            Cc = request.Cc,
            Bcc = request.Bcc,
            TemplateVariables = SerializeVariables(request.TemplateVariables),
            PriorityHint = request.PriorityHint,
            ReplyToThreadId = request.ReplyToThreadId,
            ReplyTo = replyTo,
            AttachmentFileIds = request.AttachmentFileIds,
            // Hardening Fase 9: propaga las referencias de logo/CID tal cual — mismo tipo
            // (EmailInlineAssetReference) en ambos lados, sin mapeo, porque el evento es exactamente
            // el contrato que este campo fue diseñado para viajar.
            InlineAssets = request.InlineAssets,
            InlineAttachments = request.InlineAttachments is { Count: > 0 } ? request.InlineAttachments : null,
            SenderPolicy = request.SenderPolicy,
        };

        // Guardar antes de publicar: con la transacción del handler el envío sigue entrando al outbox.
        await unitOfWork.SaveChangesAsync(ct);
        if (request.Confidential)
            await publisher.SendToQueueAsync(PostmasterQueue, evt, ct);
        else
            await publisher.PublishAsync(evt, ct);

        logger.LogInformation(
            "Email {TemplateKey} queued to Postmaster for tenant {TenantId} (log {LogId}, attempt {AttemptId}).",
            request.TemplateKey,
            request.TenantId,
            log.Id,
            attempt.Id
        );

        return new EmailDispatchResult(
            log.Id,
            attempt.Id,
            NotificationDispatchAttemptStatus.Queued,
            ProviderMessageId: null,
            Error: null
        );
    }

    // DM-02: un correo transaccional de la oficina sin buzón conectado cae al sistema solo con ReplyTo. Postmaster lo
    // ignora cuando sale por el buzón.
    private async Task<string?> ReplyToAsync(EmailDispatchRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.ReplyTo))
            return request.ReplyTo;
        // SystemBranded sale por el sistema en nombre de la oficina: las respuestas son de la oficina.
        var onBehalfOfOffice =
            request.Scope == EmailDispatchScope.TenantPreferred || request.SenderPolicy == SystemBrandedPolicy;
        if (!onBehalfOfOffice || request.Stream != EmailDispatchStream.Transactional || officeReplyTo is null)
            return null;
        return await officeReplyTo.ResolveAsync(request.TenantId, ct);
    }

    // SCR-PD: evidencia acotada; si no cabe entera se recortan variables (nunca se parte un valor).
    private static string? EvidenceJson(IReadOnlyDictionary<string, string>? evidence)
    {
        if (evidence is not { Count: > 0 })
            return null;
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in evidence)
        {
            kept[name] = value;
            if (System.Text.Json.JsonSerializer.Serialize(kept).Length > NotificationLog.MaxRenderedVariablesLength)
            {
                kept.Remove(name);
                break;
            }
        }
        return kept.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(kept);
    }

    // Tamaño decodificado estimado desde el base64 (3 bytes por cada 4 caracteres), sin decodificar.
    private static bool InlineAttachmentsTooLarge(EmailDispatchRequest request, out long totalBytes)
    {
        totalBytes = 0;
        if (request.InlineAttachments is not { Count: > 0 } attachments)
            return false;

        foreach (var attachment in attachments)
        {
            var base64 = attachment.ContentBase64 ?? string.Empty;
            var padding =
                base64.EndsWith("==", StringComparison.Ordinal) ? 2
                : base64.EndsWith('=') ? 1
                : 0;
            totalBytes += base64.Length / 4 * 3 - padding;
        }

        return totalBytes > MaxInlineAttachmentBytes;
    }

    private static IReadOnlyDictionary<string, string>? SerializeVariables(IReadOnlyDictionary<string, object>? source)
    {
        if (source is null || source.Count == 0)
            return null;
        var result = new Dictionary<string, string>(source.Count, StringComparer.Ordinal);
        foreach (var kv in source)
        {
            result[kv.Key] = kv.Value?.ToString() ?? string.Empty;
        }
        return result;
    }
}
