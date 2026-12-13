using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Domain.Emailing.Sending;

/// <summary>
/// Correo saliente con su estado, tracking y destinatarios. El cuerpo se guarda ya renderizado
/// (el render de plantillas/layout ocurre en el request, con el token del usuario); el consumer async
/// solo hace el envío. Siempre pertenece a un tenant.
/// </summary>
/// <remarks>Migration target: <b>Postmaster</b> (rename a <c>SentMessage</c>). See <c>Responsibility_Map.md</c>. Se elimina de Notification en Fase 6.</remarks>
public sealed class OutboundEmailMessage : TenantEntity
{
    private readonly List<EmailRecipient> _recipients = [];
    private readonly List<EmailDeliveryLog> _deliveryLogs = [];

    private OutboundEmailMessage() { }

    public string Subject { get; private set; } = default!;
    public string HtmlBody { get; private set; } = default!;
    public string TextBody { get; private set; } = default!;

    // Referencias de trazabilidad (no se usan para enviar; el cuerpo ya viene renderizado).
    public Guid? TemplateId { get; private set; }
    public Guid? TemplateVersionId { get; private set; }
    public Guid? CampaignId { get; private set; }

    public EmailStatus Status { get; private set; }
    public EmailPriority Priority { get; private set; }

    public Guid? ConfigurationId { get; private set; }
    public string? ProviderType { get; private set; }

    /// <summary>Referencias a adjuntos en CloudStorage (array JSON de FileIds).</summary>
    public string AttachmentFileIdsJson { get; private set; } = "[]";

    public int RetryCount { get; private set; }
    public int MaxRetries { get; private set; }
    public string? Error { get; private set; }
    public string? CorrelationId { get; private set; }

    /// <summary>
    /// A quién contesta el destinatario. Lo rellena el remitente humano (su propio correo) y es lo
    /// que permite que Postmaster envíe por el proveedor del sistema en nombre de la oficina sin que
    /// eso sea suplantación: el From dice la plataforma, el Reply-To dice la persona. Sin este dato,
    /// Postmaster deniega ese escalón en vez de mandar un correo al que nadie puede responder.
    /// </summary>
    public string? ReplyTo { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? DeliveredAtUtc { get; private set; }
    public DateTime? OpenedAtUtc { get; private set; }
    public DateTime? ClickedAtUtc { get; private set; }

    /// <summary>El destinatario lo marcó como spam. Postmaster ya suprimió la dirección.</summary>
    public DateTime? ComplainedAtUtc { get; private set; }
    public DateTime? BouncedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<EmailRecipient> Recipients => _recipients.AsReadOnly();
    public IReadOnlyCollection<EmailDeliveryLog> DeliveryLogs => _deliveryLogs.AsReadOnly();

    // F2-03 (CA-14): estados en los que el correo ya no se envía ni se reintenta (su cuerpo puede vaciarse).
    public static readonly EmailStatus[] FinishedStatuses =
    [
        EmailStatus.Sent,
        EmailStatus.Delivered,
        EmailStatus.Failed,
        EmailStatus.Bounced,
        EmailStatus.Cancelled,
    ];

    public static Result<OutboundEmailMessage> Create(
        Guid tenantId,
        string subject,
        string htmlBody,
        string textBody,
        EmailPriority priority,
        IReadOnlyList<(string Address, EmailRecipientKind Kind, string? Name)> recipients,
        string attachmentFileIdsJson,
        Guid? templateId,
        Guid? templateVersionId,
        Guid? campaignId,
        string? correlationId,
        int maxRetries = 3,
        string? replyTo = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<OutboundEmailMessage>(new Error("Email.Tenant", "Tenant is required."));

        if (string.IsNullOrWhiteSpace(subject))
            return Result.Failure<OutboundEmailMessage>(new Error("Email.Subject", "Subject is required."));

        if (string.IsNullOrWhiteSpace(htmlBody))
            return Result.Failure<OutboundEmailMessage>(new Error("Email.Body", "HTML body is required."));

        var tos = recipients.Where(r => r.Kind == EmailRecipientKind.To).ToList();
        if (tos.Count == 0)
            return Result.Failure<OutboundEmailMessage>(
                new Error("Email.Recipients", "At least one 'To' recipient is required.")
            );

        foreach (var r in recipients)
            if (!NotificationRecipient.IsValidEmail(r.Address))
                return Result.Failure<OutboundEmailMessage>(
                    new Error("Email.Recipients", $"Invalid recipient address: {r.Address}.")
                );

        var message = new OutboundEmailMessage
        {
            Id = Guid.NewGuid(),
            Subject = subject.Trim(),
            HtmlBody = htmlBody,
            TextBody = textBody ?? string.Empty,
            Priority = priority,
            Status = EmailStatus.Queued,
            AttachmentFileIdsJson = string.IsNullOrWhiteSpace(attachmentFileIdsJson) ? "[]" : attachmentFileIdsJson,
            TemplateId = templateId,
            TemplateVersionId = templateVersionId,
            CampaignId = campaignId,
            CorrelationId = correlationId is { Length: > 128 } ? correlationId[..128] : correlationId,
            MaxRetries = maxRetries,
            ReplyTo = string.IsNullOrWhiteSpace(replyTo) ? null : replyTo.Trim(),
            CreatedAtUtc = DateTime.UtcNow,
        };
        message.SetTenant(tenantId);
        foreach (var r in recipients)
            message._recipients.Add(EmailRecipient.Create(r.Address, r.Kind, r.Name));

        return Result.Success(message);
    }

    public void MarkSending()
    {
        Status = EmailStatus.Sending;
        _deliveryLogs.Add(EmailDeliveryLog.Create(EmailStatus.Sending, null));
    }

    /// <summary>Confirma el envío. Un callback tardío no pisa un rebote ni una entrega.</summary>
    public Result MarkSent(string providerType, Guid? configurationId)
    {
        if (Status is not (EmailStatus.Queued or EmailStatus.Sending or EmailStatus.Failed))
            return InvalidTransition(EmailStatus.Sent);

        Status = EmailStatus.Sent;
        ProviderType = providerType;
        ConfigurationId = configurationId;
        SentAtUtc = DateTime.UtcNow;
        Error = null;
        _deliveryLogs.Add(EmailDeliveryLog.Create(EmailStatus.Sent, providerType));
        return Result.Success();
    }

    /// <summary>Registra el fallo. Un callback tardío o repetido no pisa lo que ya se sabe del correo.</summary>
    public Result MarkFailed(string error)
    {
        if (Status is not (EmailStatus.Queued or EmailStatus.Sending))
            return InvalidTransition(EmailStatus.Failed);

        Status = EmailStatus.Failed;
        Error = error is { Length: > 1024 } ? error[..1024] : error;
        RetryCount++;
        _deliveryLogs.Add(EmailDeliveryLog.Create(EmailStatus.Failed, error));
        return Result.Success();
    }

    /// <summary>Registra el rebote. Puede llegar tarde, con el correo ya entregado.</summary>
    public Result MarkBounced(string? detail)
    {
        if (Status is not (EmailStatus.Sending or EmailStatus.Sent or EmailStatus.Delivered))
            return InvalidTransition(EmailStatus.Bounced);

        Status = EmailStatus.Bounced;
        BouncedAtUtc = DateTime.UtcNow;
        _deliveryLogs.Add(EmailDeliveryLog.Create(EmailStatus.Bounced, detail));
        return Result.Success();
    }

    /// <summary>Confirma la entrega (webhook del proveedor). Solo avanza desde Sent.</summary>
    public void MarkDelivered()
    {
        DeliveredAtUtc ??= DateTime.UtcNow;
        if (Status == EmailStatus.Sent)
            Status = EmailStatus.Delivered;
    }

    /// <summary>True si el open/click se registro por primera vez (para no duplicar contadores de campana).</summary>
    public bool MarkOpened()
    {
        if (OpenedAtUtc is not null)
            return false;
        OpenedAtUtc = DateTime.UtcNow;
        return true;
    }

    public void MarkComplained(DateTime complainedAtUtc) => ComplainedAtUtc ??= complainedAtUtc;

    public bool MarkClicked()
    {
        if (ClickedAtUtc is not null)
            return false;
        ClickedAtUtc = DateTime.UtcNow;
        return true;
    }

    /// <summary>True si el mensaje está en un estado desde el que puede (re)intentarse el envío.</summary>
    public bool CanDeliver() => (Status is EmailStatus.Queued or EmailStatus.Failed) && RetryCount < MaxRetries;

    private Result InvalidTransition(EmailStatus target) =>
        Result.Failure(new Error("Email.InvalidTransition", $"Cannot move the message from {Status} to {target}."));
}
