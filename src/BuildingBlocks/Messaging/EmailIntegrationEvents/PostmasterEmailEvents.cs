using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.EmailIntegrationEvents;

// -----------------------------------------------------------------------------
// Contratos Notifications ↔ Postmaster (Notifications_Service_Responsibility_Cleanup_Plan §19).
// Introducidos en Notifications Fase 4, publicados bajo el feature flag
// Notification:UsePostmasterDispatch — desde Hardening Fase 21 (2026-07-18) ese flag es true por
// default, así que este es el path real salvo rollback explícito. El gateway InProcess (y su
// equivalente EmailDeliveryService, Fase 19) siguen vivos como fallback; retirarlos es trabajo
// futuro fuera del plan de hardening.
// -----------------------------------------------------------------------------

/// <summary>
/// Notification pide a Postmaster despachar un email transaccional. Reemplaza al viejo
/// <see cref="EmailSendRequestedIntegrationEvent"/> (que era interno del monolito Notification).
/// </summary>
/// <remarks>
/// El cuerpo del correo VIAJA en el evento (a diferencia del legacy que solo llevaba MessageId).
/// Notification no persiste OutboundEmailMessage — la responsabilidad material vive en Postmaster.
/// El <c>NotificationLogId</c> es la clave opaca de correlación que Postmaster devuelve en los
/// callbacks para que Notification actualice el estado de su <c>NotificationDispatchAttempt</c>.
/// </remarks>
[MessageIdentity("notifications.email_send_requested.v1")]
public sealed record NotificationsEmailSendRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }

    /// <summary>
    /// Correlación opaca hacia el microservicio de Campaña que originó este envío (null para el canal
    /// existente de notificaciones automáticas de Notification) — Postmaster solo la transporta de ida
    /// y de vuelta en los callbacks de resultado, nunca la interpreta. Mismo patrón que
    /// <see cref="NotificationLogId"/>/<c>CorrespondenceDraftId</c> (Sending.SentMessage): un campo
    /// nullable por cada origen distinto, en vez de un `Metadata` genérico.
    /// </summary>
    public Guid? CampaignId { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string To { get; init; }
    public required string Subject { get; init; }
    public required string HtmlBody { get; init; }
    public required string TextBody { get; init; }
    public required string TemplateKey { get; init; }

    /// <summary>
    /// System = credenciales SMTP de TaxVision. Tenant = SMTP propio del tenant. TenantPreferred =
    /// la cadena (cuenta conectada en Connectors → SMTP propio → sistema en nombre de la oficina).
    /// Ver plan §14.5 y el doc-comment de <c>ProviderScope</c>.
    /// </summary>
    public required string RequiredProviderScope { get; init; }

    /// <summary>
    /// Dónde debe responder el destinatario. Es lo que hace que el escalón de sistema de
    /// <c>TenantPreferred</c> NO sea spoofing: el correo sale con la identidad del sistema pero la
    /// respuesta va a la oficina, y la cabecera lo dice. Sin esto, Postmaster deniega el fallback
    /// (ver <c>ProviderResolver</c>) en vez de mandar un correo al que nadie puede contestar.
    /// </summary>
    public string? ReplyTo { get; init; }

    /// <summary>System = logo TaxVision. Tenant = logo del tenant. Ver plan §14.5.</summary>
    public required string LogoScope { get; init; }

    /// <summary>Transactional = envío inmediato. Bulk = cola de campañas (Fase futura).</summary>
    public required string Stream { get; init; }

    public IReadOnlyList<string>? Cc { get; init; }
    public IReadOnlyList<string>? Bcc { get; init; }
    public IReadOnlyDictionary<string, string>? TemplateVariables { get; init; }
    public string? PriorityHint { get; init; }
    public Guid? ReplyToThreadId { get; init; }
    public IReadOnlyList<Guid>? AttachmentFileIds { get; init; }

    /// <summary>
    /// Logos/imágenes inline que Scribe resolvió al renderizar este email (Scribe Fase 4.5). Viaja
    /// como REFERENCIA, no como bytes — Postmaster ya tiene <c>IInlineAssetFetcher</c> (Fase 3.5)
    /// para descargar el contenido real de CloudStorage justo antes de armar el MIME; cargar bytes
    /// acá infla el tamaño del mensaje en la outbox/inbox de Wolverine sin necesidad.
    ///
    /// Hardening Fase 9: antes de esta fase, <see cref="ScribeRenderedEmail"/> descartaba este dato
    /// al deserializar la respuesta de Scribe, así que ningún logo llegaba nunca hasta acá — el
    /// pipeline CID completo (Scribe → Notification → Postmaster → SMTP) estaba construido pieza por
    /// pieza pero nunca conectado de punta a punta. Este campo es el eslabón que faltaba.
    /// </summary>
    public IReadOnlyList<EmailInlineAssetReference>? InlineAssets { get; init; }

    /// <summary>
    /// Adjuntos pequeños generados en memoria (p. ej. el <c>.ics</c> de una reunión, F6). Viajan como
    /// bytes en base64, a diferencia de <see cref="AttachmentFileIds"/> (referencias a CloudStorage):
    /// no hay archivo que subir ni que borrar después. Notification valida el tope total (256 KB) antes
    /// de publicar; Postmaster los suma a los adjuntos de CloudStorage al armar el MIME.
    /// </summary>
    public IReadOnlyList<EmailInlineAttachment>? InlineAttachments { get; init; }

    /// <summary>
    /// Política de remitente de la plantilla (Scribe, SCR-004): <c>SystemOnly</c>, <c>SystemBranded</c>,
    /// <c>OfficePreferred</c> u <c>OfficeOnly</c>. Opcional: sin ella Postmaster la deduce de
    /// <see cref="RequiredProviderScope"/>, que se sigue enviando; un valor desconocido vale <c>SystemOnly</c>.
    /// </summary>
    public string? SenderPolicy { get; init; }
}

/// <summary>Adjunto en memoria para <see cref="NotificationsEmailSendRequestedIntegrationEvent.InlineAttachments"/>.</summary>
public sealed record EmailInlineAttachment(string FileName, string ContentType, string ContentBase64);

/// <summary>
/// Referencia (no bytes) a un asset embebido por Content-ID — mismo shape que
/// <c>TaxVision.Scribe.Application.Rendering.InlineAsset</c> (origen del dato) y
/// <c>TaxVision.Postmaster.Domain.Sending.InlineAsset</c> (destino, valida el mismo shape vía su
/// factory <c>Create</c>). Vive en BuildingBlocks porque cruza los tres servicios del pipeline de
/// logos: es el tipo de <c>ScribeRenderedEmail.InlineAssets</c> (DTO interno de Notification) y de
/// <see cref="NotificationsEmailSendRequestedIntegrationEvent.InlineAssets"/> (evento sobre el wire).
/// </summary>
/// <param name="OwnerTenantId">De quién es el archivo en CloudStorage (oficina o plataforma). Null = emisor anterior.</param>
public sealed record EmailInlineAssetReference(
    string ContentId,
    Guid CloudStorageFileId,
    string ContentType,
    long SizeBytes,
    Guid? OwnerTenantId = null
);

/// <summary>Postmaster confirma que entregó el email al MTA con éxito.</summary>
[MessageIdentity("postmaster.email_delivery.succeeded.v1")]
public sealed record PostmasterEmailDeliverySucceededIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }

    /// <summary>Id opaco del envío material en Postmaster (SentMessage.Id).</summary>
    public required Guid SentMessageId { get; init; }

    /// <summary>Id devuelto por el proveedor SMTP (message-id header, útil para tracking).</summary>
    public string? ProviderMessageId { get; init; }

    /// <summary>Correlación de vuelta hacia Campaña — ver <see cref="NotificationsEmailSendRequestedIntegrationEvent.CampaignId"/>.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary>Por dónde salió (<c>SystemProvider</c> o <c>TenantMailbox</c>); opcional, para el registro de Notification.</summary>
    public string? DeliveryLane { get; init; }

    /// <summary>Por qué salió por ahí (<c>system_branded</c>, <c>no_mailbox</c>, <c>mailbox_failed</c>…); opcional.</summary>
    public string? SenderDecisionReason { get; init; }

    public required DateTime EventAtUtc { get; init; }
}

/// <summary>Postmaster falló el envío tras agotar reintentos.</summary>
[MessageIdentity("postmaster.email_delivery.failed.v1")]
public sealed record PostmasterEmailDeliveryFailedIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }
    public required Guid SentMessageId { get; init; }
    public string? ProviderMessageId { get; init; }
    public required string Reason { get; init; }

    /// <summary>Correlación de vuelta hacia Campaña — ver <see cref="NotificationsEmailSendRequestedIntegrationEvent.CampaignId"/>.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary>Por dónde salió (<c>SystemProvider</c> o <c>TenantMailbox</c>); opcional, para el registro de Notification.</summary>
    public string? DeliveryLane { get; init; }

    /// <summary>Por qué salió por ahí (<c>system_branded</c>, <c>no_mailbox</c>, <c>mailbox_failed</c>…); opcional.</summary>
    public string? SenderDecisionReason { get; init; }

    public required DateTime EventAtUtc { get; init; }
}

/// <summary>Bounce detectado por webhook (permanent/soft) sobre un envío ya Sent.</summary>
[MessageIdentity("postmaster.email_delivery.bounced.v1")]
public sealed record PostmasterEmailDeliveryBouncedIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }
    public required Guid SentMessageId { get; init; }
    public string? ProviderMessageId { get; init; }
    public required string BounceType { get; init; }
    public required string Reason { get; init; }

    /// <summary>Correlación de vuelta hacia Campaña — ver <see cref="NotificationsEmailSendRequestedIntegrationEvent.CampaignId"/>.</summary>
    public Guid? CampaignId { get; init; }

    public required DateTime EventAtUtc { get; init; }
}

/// <summary>El destinatario estaba en la suppression list de Postmaster; el envío no se intentó.</summary>
[MessageIdentity("postmaster.email_delivery.suppressed.v1")]
public sealed record PostmasterEmailDeliverySuppressedIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }
    public required Guid SentMessageId { get; init; }
    public required string SuppressionReason { get; init; }

    /// <summary>Correlación de vuelta hacia Campaña — ver <see cref="NotificationsEmailSendRequestedIntegrationEvent.CampaignId"/>.</summary>
    public Guid? CampaignId { get; init; }

    /// <summary>Por dónde salió (<c>SystemProvider</c> o <c>TenantMailbox</c>); opcional, para el registro de Notification.</summary>
    public string? DeliveryLane { get; init; }

    /// <summary>Por qué salió por ahí (<c>system_branded</c>, <c>no_mailbox</c>, <c>mailbox_failed</c>…); opcional.</summary>
    public string? SenderDecisionReason { get; init; }

    public required DateTime EventAtUtc { get; init; }
}

/// <summary>
/// La notificación era tenant-scoped y el tenant NO tiene TenantEmailProvider configurado.
/// Postmaster no intentó enviar. Notification puede escalar in-app al tenant admin con CTA
/// "Configurá tu SMTP" (plan §17, §19).
/// </summary>
[MessageIdentity("postmaster.email_delivery.provider_not_configured.v1")]
public sealed record PostmasterEmailDeliveryProviderNotConfiguredIntegrationEvent : IntegrationEvent
{
    public required Guid NotificationLogId { get; init; }
    public required Guid DispatchAttemptId { get; init; }

    /// <summary>Correlación de vuelta hacia Campaña — ver <see cref="NotificationsEmailSendRequestedIntegrationEvent.CampaignId"/>.</summary>
    public Guid? CampaignId { get; init; }

    public required DateTime EventAtUtc { get; init; }
}
