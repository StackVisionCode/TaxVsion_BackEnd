using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>Errores de dominio centralizados del aggregate <see cref="Campaign"/>.</summary>
public static class CampaignErrors
{
    public static readonly Error TenantRequired = new("Campaign.Tenant", "TenantId is required.");
    public static readonly Error CreatedByRequired = new("Campaign.CreatedBy", "CreatedByUserId is required.");
    public static readonly Error NameRequired = new("Campaign.Name", "Name is required.");

    /// <summary>F3-06 (CA-16).</summary>
    public static readonly Error UnsafeHtml = new(
        "Campaign.UnsafeHtml",
        "The message contains scripts, forms, frames or javascript links, which campaigns cannot send."
    );
    public static readonly Error NameTooLong = new("Campaign.NameTooLong", "Name exceeds the maximum length.");
    public static readonly Error ChannelsRequired = new("Campaign.Channels", "At least one channel is required.");
    public static readonly Error MessageRequired = new("Campaign.Message", "Message content is required.");
    public static readonly Error MessageTooLong = new("Campaign.MessageTooLong", "Message exceeds the maximum length.");
    public static readonly Error SubjectTooLong = new("Campaign.SubjectTooLong", "Subject exceeds the maximum length.");
    public static readonly Error TitleTooLong = new("Campaign.TitleTooLong", "Title exceeds the maximum length.");
    public static readonly Error ContentChannelNotSelected = new(
        "Campaign.ContentChannelNotSelected",
        "The content's channel is not one of the campaign's channels."
    );
    public static readonly Error ContentChannelInvalid = new(
        "Campaign.ContentChannelInvalid",
        "Content must target exactly one channel."
    );
    public static readonly Error NotDraft = new("Campaign.NotDraft", "The campaign can only be edited while in Draft.");
    public static readonly Error NotReady = new("Campaign.NotReady", "The campaign is not in a Ready state.");
    public static readonly Error Archived = new("Campaign.Archived", "The campaign is archived.");
    public static readonly Error InvalidTransition = new("Campaign.InvalidTransition", "Invalid state transition.");
    public static readonly Error NotFound = new("Campaign.NotFound", "Campaign not found.");
    public static readonly Error SenderRequired = new("Campaign.SenderRequired", "A sender profile id is required.");
    public static readonly Error SenderChannelNotSelected = new(
        "Campaign.SenderChannelNotSelected",
        "The sender's channel is not one of the campaign's channels."
    );
    public static readonly Error PurposeRequired = new(
        "Campaign.Purpose.Required",
        "Choose whether the campaign is an office update or a promotion."
    );
    public static readonly Error PushTitleTooLong = new Error(
        "Campaign.Content.PushTitleTooLong",
        "The push title is too long."
    ).WithParams(("max", PushNotificationText.MaxTitleLength));
    public static readonly Error PushBodyTooLong = new Error(
        "Campaign.Content.PushBodyTooLong",
        "The push message is too long."
    ).WithParams(("max", PushNotificationText.MaxBodyLength));

    public static Error VariableNotAllowed(string variable) =>
        new Error(
            "Campaign.Content.VariableNotAllowed",
            "Only {{first_name}} and {{full_name}} can be used in push and in-app messages."
        ).WithParams(("variable", variable));

    public static readonly Error InAppTitleTooLong = new Error(
        "Campaign.Content.InAppTitleTooLong",
        "The in-app title is too long."
    ).WithParams(("max", InAppNotice.MaxTitleLength));
    public static readonly Error InAppBodyTooLong = new Error(
        "Campaign.Content.InAppBodyTooLong",
        "The in-app message is too long."
    ).WithParams(("max", InAppNotice.MaxBodyLength));
    public static readonly Error InAppExpiryOutOfRange = new Error(
        "Campaign.Content.InAppExpiryOutOfRange",
        "The in-app message must expire after 1 to 90 days."
    ).WithParams(("min", InAppNotice.MinExpiresAfterDays), ("max", InAppNotice.MaxExpiresAfterDays));

    public static Error InAppActionNotAllowed(string action) =>
        new Error("Campaign.Content.InAppActionNotAllowed", "This button destination is not available.").WithParams(
            ("action", action)
        );

    // CMP-016: ya hay dos runs con Push o In-App abiertos en la oficina.
    public static readonly Error ConcurrencyExceeded = new(
        "Campaign.Concurrency.Exceeded",
        "Your office already has the most campaigns with push or in-app messages sending at once. Try again when one finishes."
    );

    // CMP-018: el tope sale de la foto de derechos de la oficina.
    public static Error ConcurrencyExceededFor(int max) => ConcurrencyExceeded.WithParams(("max", max));

    // CMP-015: un envío manual necesita más destinatarios del canal de los que quedan en la cuota del mes.
    public static Error QuotaExceeded(CampaignChannel channel, long needed, long remaining, DateTime? resetsAtUtc) =>
        new Error(
            "Campaign.Quota.Exceeded",
            "This campaign needs more free messages on this channel than your office has left this month."
        ).WithParams(
            ("channel", channel.ToString()),
            ("needed", needed),
            ("remaining", remaining),
            ("resetsAtUtc", resetsAtUtc)
        );

    // CMP-017: un envío manual con Push dentro de las horas silenciosas de la oficina; el CRM ofrece programarlo.
    public static Error PushQuietHours(DateTime opensAtUtc) =>
        new Error(
            "Campaign.Push.QuietHours",
            "Push messages are not sent during quiet hours in your office's time zone."
        ).WithParams(("opensAtUtc", opensAtUtc));

    // CMP-019: el canal está restringido para la oficina.
    public static Error ChannelBlocked(CampaignChannel channel, string state, DateTime? untilUtc) =>
        new Error("Campaign.Channel.Blocked", "This channel is restricted for your office.").WithParams(
            ("channel", channel.ToString()),
            ("state", state),
            ("until", untilUtc)
        );

    // El canal está apagado por configuración de la plataforma (p. ej. Push mientras no se habilita).
    public static Error ChannelDisabled(CampaignChannel channel) =>
        new Error("Campaign.Channel.Disabled", "This channel is not available yet.").WithParams(
            ("channel", channel.ToString())
        );
}
