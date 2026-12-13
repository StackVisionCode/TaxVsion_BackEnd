using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// Aggregate root de la <b>definición</b> de una campaña (orquestador agnóstico de canal, SIN
/// dinero — <c>documents/architecture/campaigns/campaigns/Domain_Design.md</c>). Estados:
/// <c>Draft → Ready → Scheduled → Archived</c>. Editable solo en <c>Draft</c>. No envía, no
/// materializa audiencia, no toca saldo — eso vive en <c>CampaignRun</c> y los ejecutores (fases
/// posteriores). Cada transición tiene su método explícito y devuelve <see cref="Result"/> (sin
/// <c>ChangeStatus(x)</c> genérico).
/// </summary>
public sealed class Campaign : TenantEntity
{
    public const int MaxNameLength = 200;

    private readonly List<CampaignSenderSelection> _senders = [];
    private readonly List<CampaignContent> _contents = [];

    private Campaign() { }

    public const int MaxSubjectLength = 300;
    public const int MaxTitleLength = 200;

    // Generoso para permitir HTML de email con imágenes embebidas (dataURL). La columna ya es nvarchar(max).
    public const int MaxMessageLength = 500_000;

    public string Name { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedByUserId { get; private set; }
    public CampaignChannel Channels { get; private set; }

    /// <summary>Asunto (Email). Opcional; para SMS/Push no aplica.</summary>
    public string? Subject { get; private set; }

    /// <summary>Cuerpo/mensaje del contenido (HTML/texto para Email, texto para SMS). Contenido mínimo del slice.</summary>
    public string Message { get; private set; } = default!;
    public CampaignStatus Status { get; private set; }

    /// <summary>Propósito elegido. <c>null</c> solo en campañas creadas antes de que existiera.</summary>
    public CampaignPurpose? Purpose { get; private set; }

    /// <summary>Propósito con el que salen Push e In-App: sin elegir cuenta como promoción (solo a quien la activó).</summary>
    public CampaignPurpose PurposeForDelivery => Purpose ?? CampaignPurpose.Promotion;

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Remitente seleccionado por canal (0..1 por canal). La campaña solo referencia el <c>SenderProfile</c> por id.</summary>
    public IReadOnlyCollection<CampaignSenderSelection> Senders => _senders.AsReadOnly();

    /// <summary>Contenido por canal (0..1 por canal). Si un canal no tiene contenido propio, el dispatch cae al <c>Message</c>/<c>Subject</c> base.</summary>
    public IReadOnlyCollection<CampaignContent> Contents => _contents.AsReadOnly();

    // ------------------------------------------------------------------
    // Factory
    // ------------------------------------------------------------------

    public static Result<Campaign> Create(
        Guid tenantId,
        Guid createdByUserId,
        string name,
        CampaignChannel channels,
        string message,
        string? subject,
        CampaignPurpose? purpose
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<Campaign>(CampaignErrors.TenantRequired);
        if (!IsValidPurpose(purpose))
            return Result.Failure<Campaign>(CampaignErrors.PurposeRequired);
        if (createdByUserId == Guid.Empty)
            return Result.Failure<Campaign>(CampaignErrors.CreatedByRequired);

        var nameResult = NormalizeName(name);
        if (nameResult.IsFailure)
            return Result.Failure<Campaign>(nameResult.Error);

        if (channels == CampaignChannel.None)
            return Result.Failure<Campaign>(CampaignErrors.ChannelsRequired);

        var contentResult = NormalizeContent(message, subject);
        if (contentResult.IsFailure)
            return Result.Failure<Campaign>(contentResult.Error);

        var now = DateTime.UtcNow;
        var campaign = new Campaign
        {
            Id = Guid.NewGuid(),
            Name = nameResult.Value,
            CreatedByUserId = createdByUserId,
            Channels = channels,
            Message = contentResult.Value.Message,
            Subject = contentResult.Value.Subject,
            Status = CampaignStatus.Draft,
            Purpose = purpose,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        campaign.SetTenant(tenantId);
        return Result.Success(campaign);
    }

    // ------------------------------------------------------------------
    // Edición (solo en Draft)
    // ------------------------------------------------------------------

    public Result Rename(string name)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        var nameResult = NormalizeName(name);
        if (nameResult.IsFailure)
            return nameResult;

        Name = nameResult.Value;
        Touch();
        return Result.Success();
    }

    public Result SetChannels(CampaignChannel channels)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        if (channels == CampaignChannel.None)
            return Result.Failure(CampaignErrors.ChannelsRequired);

        Channels = channels;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Fija el propósito (solo en <c>Draft</c>). Sin valor conserva el que ya tiene; una campaña sin propósito no
    /// puede seguir sin él.
    /// </summary>
    public Result ChoosePurpose(CampaignPurpose? purpose)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        if (purpose is null)
            return Purpose is null ? Result.Failure(CampaignErrors.PurposeRequired) : Result.Success();
        if (!IsValidPurpose(purpose))
            return Result.Failure(CampaignErrors.PurposeRequired);

        Purpose = purpose;
        Touch();
        return Result.Success();
    }

    public Result SetContent(string message, string? subject)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        var contentResult = NormalizeContent(message, subject);
        if (contentResult.IsFailure)
            return Result.Failure(contentResult.Error);

        Message = contentResult.Value.Message;
        Subject = contentResult.Value.Subject;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Selecciona (upsert) el remitente para un canal — solo en <c>Draft</c>. El canal debe ser único y
    /// estar entre los canales de la campaña. La validación de que el <c>SenderProfile</c> existe, es del
    /// tenant, está Active y es de ese canal la hace el handler (necesita el repo).
    /// </summary>
    public Result SetSender(CampaignChannel channel, Guid senderProfileId)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        if (channel == CampaignChannel.None || (channel & (channel - 1)) != 0)
            return Result.Failure(CampaignErrors.ChannelsRequired);
        if (!Channels.HasFlag(channel))
            return Result.Failure(CampaignErrors.SenderChannelNotSelected);
        if (senderProfileId == Guid.Empty)
            return Result.Failure(CampaignErrors.SenderRequired);

        var existing = _senders.Find(s => s.Channel == channel);
        if (existing is null)
            _senders.Add(new CampaignSenderSelection(Id, TenantId, channel, senderProfileId));
        else
            existing.Point(senderProfileId);

        Touch();
        return Result.Success();
    }

    public Result ClearSender(CampaignChannel channel)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        var existing = _senders.Find(s => s.Channel == channel);
        if (existing is not null)
        {
            _senders.Remove(existing);
            Touch();
        }
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Contenido por canal (override multicanal) — solo en Draft
    // ------------------------------------------------------------------

    /// <summary>
    /// Define (upsert) el contenido de UN canal. El canal debe ser un flag único y estar entre los canales
    /// de la campaña. <paramref name="subject"/> aplica a Email, <paramref name="title"/> a Push e In-App; el
    /// <paramref name="body"/> es obligatorio para todos. La caducidad y el botón solo aplican a In-App. Solo en
    /// <c>Draft</c>.
    /// </summary>
    public Result SetChannelContent(
        CampaignChannel channel,
        string? subject,
        string? title,
        string body,
        int? inAppExpiresAfterDays = null,
        string? inAppAction = null
    )
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        if (channel == CampaignChannel.None || (channel & (channel - 1)) != 0)
            return Result.Failure(CampaignErrors.ContentChannelInvalid);
        if (!Channels.HasFlag(channel))
            return Result.Failure(CampaignErrors.ContentChannelNotSelected);

        // In-App primero: sus límites son los que el autor tiene que ver.
        Result<InAppNotice>? inApp =
            channel == CampaignChannel.InApp
                ? InAppNotice.Create(
                    Trimmed(title) ?? Trimmed(subject),
                    body.Trim(),
                    inAppExpiresAfterDays,
                    inAppAction
                )
                : null;
        if (inApp is { IsFailure: true })
            return Result.Failure(inApp.Error);

        var normalized = NormalizeChannelContent(subject, title, body);
        if (normalized.IsFailure)
            return Result.Failure(normalized.Error);

        var (nSubject, nTitle, nBody) = normalized.Value;
        if (channel == CampaignChannel.Push)
        {
            var push = PushNotificationText.Create(nTitle, nBody);
            if (push.IsFailure)
                return Result.Failure(push.Error);
        }

        var content = _contents.Find(c => c.Channel == channel);
        if (content is null)
        {
            content = new CampaignContent(Id, TenantId, channel, nSubject, nTitle, nBody);
            _contents.Add(content);
        }
        else
            content.Update(nSubject, nTitle, nBody);
        if (inApp is not null)
            content.SetInAppOptions(inApp.Value);

        Touch();
        return Result.Success();
    }

    public Result ClearChannelContent(CampaignChannel channel)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        var existing = _contents.Find(c => c.Channel == channel);
        if (existing is not null)
        {
            _contents.Remove(existing);
            Touch();
        }
        return Result.Success();
    }

    /// <summary>Contenido propio del canal, o <c>null</c> si el canal cae al <c>Message</c>/<c>Subject</c> base.</summary>
    public CampaignContent? GetContentFor(CampaignChannel channel) => _contents.Find(c => c.Channel == channel);

    // ------------------------------------------------------------------
    // Ciclo de vida
    // ------------------------------------------------------------------

    /// <summary>Draft → Ready. Revalida que la definición esté completa (nombre, ≥1 canal y texto Push válido).</summary>
    public Result MarkReady()
    {
        if (Status == CampaignStatus.Archived)
            return Result.Failure(CampaignErrors.Archived);
        if (Status != CampaignStatus.Draft)
            return Result.Failure(CampaignErrors.InvalidTransition);
        if (Channels == CampaignChannel.None)
            return Result.Failure(CampaignErrors.ChannelsRequired);
        var notices = EnsureNoticesFit();
        if (notices.IsFailure)
            return notices;

        Status = CampaignStatus.Ready;
        Touch();
        return Result.Success();
    }

    /// <summary>Ready/Scheduled → Draft, para volver a editar. No aplica a Archived.</summary>
    public Result RevertToDraft()
    {
        if (Status == CampaignStatus.Archived)
            return Result.Failure(CampaignErrors.Archived);
        if (Status == CampaignStatus.Draft)
            return Result.Success();

        Status = CampaignStatus.Draft;
        Touch();
        return Result.Success();
    }

    /// <summary>Solo se envía o se agenda una campaña lista: un borrador todavía se está preparando.</summary>
    public Result EnsureReadyToSend() =>
        Status switch
        {
            CampaignStatus.Archived => Result.Failure(CampaignErrors.Archived),
            CampaignStatus.Draft => Result.Failure(CampaignErrors.NotReady),
            _ => EnsureNoticesFit(),
        };

    /// <summary>Los textos que salen por Push e In-App cumplen sus reglas.</summary>
    public Result EnsureNoticesFit()
    {
        var push = EnsurePushTextFits();
        return push.IsFailure ? push : EnsureInAppNoticeFits();
    }

    /// <summary>Con In-App entre los canales, su aviso (el propio o el asunto y mensaje base) cumple las reglas.</summary>
    public Result EnsureInAppNoticeFits()
    {
        if (!Channels.HasFlag(CampaignChannel.InApp))
            return Result.Success();
        var notice = InAppNoticeForDelivery();
        return notice.IsFailure ? Result.Failure(notice.Error) : Result.Success();
    }

    /// <summary>
    /// Aviso In-App que sale: el contenido propio del canal con su caducidad y botón o, si falta, el asunto y mensaje
    /// base con 30 días y sin botón.
    /// </summary>
    public Result<InAppNotice> InAppNoticeForDelivery()
    {
        var own = GetContentFor(CampaignChannel.InApp);
        return own is null
            ? InAppNotice.Create(Subject, Message.Trim())
            : InAppNotice.Create(
                own.Title ?? own.Subject,
                own.Body.Trim(),
                own.InAppExpiresAfterDays,
                own.InAppAction?.ToString()
            );
    }

    /// <summary>
    /// Con Push entre los canales, el texto que sale por Push (el propio o, si falta, el asunto y mensaje base)
    /// cumple las reglas de <see cref="PushNotificationText"/>.
    /// </summary>
    public Result EnsurePushTextFits()
    {
        if (!Channels.HasFlag(CampaignChannel.Push))
            return Result.Success();

        var own = GetContentFor(CampaignChannel.Push);
        var push = own is null
            ? PushNotificationText.Create(Subject, Message)
            : PushNotificationText.Create(own.Subject ?? own.Title, own.Body);
        return push.IsFailure ? Result.Failure(push.Error) : Result.Success();
    }

    public Result Archive()
    {
        if (Status == CampaignStatus.Archived)
            return Result.Failure(CampaignErrors.InvalidTransition);

        Status = CampaignStatus.Archived;
        Touch();
        return Result.Success();
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private Result EnsureDraft()
    {
        if (Status == CampaignStatus.Archived)
            return Result.Failure(CampaignErrors.Archived);
        return Status == CampaignStatus.Draft ? Result.Success() : Result.Failure(CampaignErrors.NotDraft);
    }

    private static bool IsValidPurpose(CampaignPurpose? purpose) =>
        purpose is CampaignPurpose.OfficeUpdate or CampaignPurpose.Promotion;

    private static Result<string> NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<string>(CampaignErrors.NameRequired);

        var trimmed = name.Trim();
        return trimmed.Length > MaxNameLength
            ? Result.Failure<string>(CampaignErrors.NameTooLong)
            : Result.Success(trimmed);
    }

    private static Result<(string Message, string? Subject)> NormalizeContent(string message, string? subject)
    {
        if (string.IsNullOrWhiteSpace(message))
            return Result.Failure<(string, string?)>(CampaignErrors.MessageRequired);
        if (message.Length > MaxMessageLength)
            return Result.Failure<(string, string?)>(CampaignErrors.MessageTooLong);
        if (CampaignHtmlPolicy.IsUnsafe(message))
            return Result.Failure<(string, string?)>(CampaignErrors.UnsafeHtml);

        var normalizedSubject = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
        if (normalizedSubject is { Length: > MaxSubjectLength })
            return Result.Failure<(string, string?)>(CampaignErrors.SubjectTooLong);

        return Result.Success((message, normalizedSubject));
    }

    private static Result<(string? Subject, string? Title, string Body)> NormalizeChannelContent(
        string? subject,
        string? title,
        string body
    )
    {
        if (string.IsNullOrWhiteSpace(body))
            return Result.Failure<(string?, string?, string)>(CampaignErrors.MessageRequired);
        if (body.Length > MaxMessageLength)
            return Result.Failure<(string?, string?, string)>(CampaignErrors.MessageTooLong);
        if (CampaignHtmlPolicy.IsUnsafe(body))
            return Result.Failure<(string?, string?, string)>(CampaignErrors.UnsafeHtml);

        var nSubject = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
        if (nSubject is { Length: > MaxSubjectLength })
            return Result.Failure<(string?, string?, string)>(CampaignErrors.SubjectTooLong);

        var nTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (nTitle is { Length: > MaxTitleLength })
            return Result.Failure<(string?, string?, string)>(CampaignErrors.TitleTooLong);

        return Result.Success((nSubject, nTitle, body));
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void Touch() => UpdatedAtUtc = DateTime.UtcNow;
}
