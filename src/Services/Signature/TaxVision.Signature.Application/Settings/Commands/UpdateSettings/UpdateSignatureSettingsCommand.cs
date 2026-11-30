using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;

namespace TaxVision.Signature.Application.Settings.Commands.UpdateSettings;

public sealed record UpdateSignatureSettingsCommand(
    Guid TenantId,
    Guid ChangedByUserId,
    VerificationChannel AllowedChannels,
    VerificationChannel DefaultChannel,
    int DefaultTokenExpirationHours,
    bool RemindersEnabledByDefault,
    int DefaultReminderIntervalHours,
    bool GenerateCertificateByDefault,
    bool AllowEmployeeOwnSignature,
    long MaxPdfBytes,
    int MaxPagesPerDocument,
    // Los años de retención no van aquí: los fija la oficina en Cumplimiento (Tenant).
    bool AllowPurge,
    // F7 — null = no tocar.
    bool? SendPartialCopyDefault = null,
    PartialCopyAudienceKind? PartialCopyDefaultAudienceKind = null,
    bool? SendSealedDocumentDefault = null,
    bool? ExpirationEnabledByDefault = null,
    bool? SendCertificateToSignersDefault = null,
    bool? RequiresConsentByDefault = null,
    DeliveryPolicyInput? Delivery = null,
    bool? ShowSignatureFrame = null,
    DateStampFormat? DateStampFormat = null,
    // Pie de la oficina (Compact o None); null = no tocar.
    FooterMode? FooterMode = null
);

public sealed record DeliveryPolicyInput(
    int LinkLifetimeDays,
    bool AllowPublicReissue,
    bool AttachDocuments,
    long MaxAttachmentBytes
);
