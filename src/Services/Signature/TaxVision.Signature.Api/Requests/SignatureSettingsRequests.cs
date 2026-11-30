namespace TaxVision.Signature.Api.Requests;

/// <summary>
/// Cuerpo del PUT /signature/settings. Reemplaza toda la configuración del tenant de
/// una vez (semántica PUT). Los canales se pasan como lista de nombres de enum para
/// que el JSON sea legible; el controller los convierte al bitmask antes de despachar.
/// </summary>
public sealed record UpdateSignatureSettingsBody(
    IReadOnlyList<string> AllowedVerificationChannels,
    string DefaultVerificationChannel,
    int DefaultTokenExpirationHours,
    bool RemindersEnabledByDefault,
    bool GenerateCertificateByDefault,
    DocumentLimitsBody DocumentLimits,
    RetentionPolicyBody RetentionPolicy,
    // Default 48h (cada 2 días); opcional para retro-compat con clientes que no lo envían.
    int DefaultReminderIntervalHours = 48,
    // Gobernanza de firma del preparador (My Signature); opcional, default true (norma industria).
    bool AllowEmployeeOwnSignature = true,
    // F7 — defaults de entrega. Opcionales para retro-compat; omitirlos = no tocar.
    bool? SendPartialCopyDefault = null,
    // "All" o "Specific". Specific sin lista es inválido como default; lo rechaza el dominio.
    string? PartialCopyDefaultAudienceKind = null,
    bool? SendSealedDocumentDefault = null,
    bool? ExpirationEnabledByDefault = null,
    // null = no tocar. Emailar el certificado a los firmantes (solo surte efecto si además se genera) y
    // exigir el consentimiento ESIGN/UETA por default (política legal del despacho).
    bool? SendCertificateToSignersDefault = null,
    bool? RequiresConsentByDefault = null,
    // Entrega de los documentos firmados; null = no tocar (clientes que aún no lo envían).
    DeliveryPolicyBody? Delivery = null,
    // Estampado: marco de la firma y formato de fecha ("MonthDayYear", "DayMonthYear", "IsoDate"); null = no tocar.
    bool? ShowSignatureFrame = null,
    string? DateStampFormat = null,
    // Pie de la oficina: "Compact" o "None"; null = no tocar.
    string? FooterMode = null
);

public sealed record DeliveryPolicyBody(
    int LinkLifetimeDays,
    bool AllowPublicReissue,
    bool AttachDocuments,
    long MaxAttachmentBytes
);

public sealed record DocumentLimitsBody(long MaxPdfBytes, int MaxPagesPerDocument);

/// <summary>
/// Solo <paramref name="AllowPurge"/> cambia algo. <paramref name="RetentionYears"/> se acepta para no romper clientes
/// que aún lo envían, pero se ignora: los años los fija la oficina en Cumplimiento (Tenant).
/// </summary>
public sealed record RetentionPolicyBody(bool AllowPurge, int? RetentionYears = null);
