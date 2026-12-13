using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Sharing;

public static class ShareErrors
{
    public static readonly Error NotFound = new("ShareLink.NotFound", "The share link was not found.");
    public static readonly Error InvalidMaxAccessCount = new(
        "ShareLink.InvalidMaxAccessCount",
        "MaxAccessCount must be greater than zero when provided."
    );
    public static readonly Error ExpirationInPast = new(
        "ShareLink.ExpirationInPast",
        "The expiration date must be in the future."
    );
    public static readonly Error AlreadyRevoked = new("ShareLink.AlreadyRevoked", "The share link is already revoked.");
    public static readonly Error PublicSharingDisabled = new(
        "ShareLink.PublicSharingDisabled",
        "Public share links are disabled for this tenant."
    );
    public static readonly Error ElevatedPermissionRequiresManage = new(
        "ShareLink.ElevatedPermissionRequiresManage",
        "Only an actor with cloudstorage.share.manage can grant Upload or EditMetadata on a share link."
    );
    public static readonly Error RecipientsRequired = new(
        "ShareLink.RecipientsRequired",
        "SpecificUsers and ExternalRecipients visibility require at least one recipient."
    );
    public static readonly Error RecursiveOnlyForFolders = new(
        "ShareLink.RecursiveOnlyForFolders",
        "IsRecursive and AppliesToFutureItems only apply to a Folder share link."
    );
    public static readonly Error Forbidden = new(
        "ShareLink.Forbidden",
        "The actor cannot manage share links for this resource."
    );

    /// <summary>Fase C4 (completitud) — un link Public nunca puede otorgar Upload/EditMetadata (§20.4 del plan).</summary>
    public static readonly Error ElevatedPermissionNotAllowedOnPublicLink = new(
        "ShareLink.ElevatedPermissionNotAllowedOnPublicLink",
        "A Public share link can never grant Upload or EditMetadata."
    );

    public static readonly Error LinkSharingDisabled = new(
        "ShareLink.LinkSharingDisabled",
        "Link-only external sharing is disabled for this tenant."
    );
    public static readonly Error PasswordRequiredForLinkShare = new(
        "ShareLink.PasswordRequiredForLinkShare",
        "This tenant requires a password on external share links."
    );

    public static Error PasswordTooShort(int minLength) =>
        new("ShareLink.PasswordTooShort", $"Share link passwords must have at least {minLength} characters.");

    public static Error DownloadsExceedMax(int max) =>
        new("ShareLink.DownloadsExceedMax", $"External share links allow at most {max} downloads.");

    public static readonly Error PasswordInvalid = new(
        "ShareLink.PasswordInvalid",
        "That password didn't match. Try again."
    );
    public static readonly Error PasswordLocked = new(
        "ShareLink.PasswordLocked",
        "Too many wrong passwords. Try again later."
    );

    // SP-06: código del destinatario externo. Un solo mensaje para "no existe" y "no coincide".
    public static readonly Error RecipientCodeInvalid = new(
        "ShareLink.RecipientCodeInvalid",
        "That code is not valid. Check it or ask for a new one."
    );
    public static readonly Error RecipientCodeLocked = new(
        "ShareLink.RecipientCodeLocked",
        "Too many wrong codes. Try again later."
    );
    public static readonly Error RecipientCodeTooSoon = new(
        "ShareLink.RecipientCodeTooSoon",
        "A code was just sent. Wait a moment before asking for another."
    );
    public static readonly Error ShareLifetimeExceedsMax = new(
        "ShareLink.ShareLifetimeExceedsMax",
        "The expiration exceeds the maximum lifetime allowed for external share links."
    );
}
