namespace TaxVision.Postmaster.Application.Operations;

/// <summary>
/// V2-F8-L06: conteos de entrega en la ventana (por fecha de encolado). Destinatarios por resultado del proveedor;
/// <see cref="Unconfirmed"/> son correos sin reconciliar (vigentes, sin ventana). Sin direcciones ni contenido.
/// </summary>
public sealed record DeliveryCounts(
    int Messages,
    int Recipients,
    int Delivered,
    int SoftBounced,
    int HardBounced,
    int Rejected,
    int Complained,
    int SuppressedAtSend,
    int Unconfirmed
)
{
    public static DeliveryCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>Supresiones vigentes por motivo (stock, sin ventana).</summary>
public sealed record SuppressionCounts(int HardBounce, int Complaint, int Manual, int AbuseReport)
{
    public static SuppressionCounts Empty { get; } = new(0, 0, 0, 0);
}

public sealed record TenantDeliveryHealth(Guid TenantId, DeliveryCounts Delivery, SuppressionCounts Suppressions);

/// <summary>Resumen global y por oficina; las oficinas ordenadas por lo que más necesita atención.</summary>
public sealed record DeliveryHealthOverview(
    DateTime FromUtc,
    DateTime ToUtc,
    DeliveryCounts Delivery,
    SuppressionCounts Suppressions,
    IReadOnlyList<TenantDeliveryHealth> Tenants
);

/// <summary>Un destinatario con rebote o queja: enmascarado, sin asunto ni diagnóstico del proveedor.</summary>
public sealed record BounceEntry(
    Guid SentMessageId,
    string MaskedRecipient,
    string Outcome,
    DateTime? OutcomeAtUtc,
    string Stream,
    string? TemplateKey
);

public sealed record TenantBounceSummary(
    Guid TenantId,
    DateTime FromUtc,
    DateTime ToUtc,
    int HardBounced,
    int SoftBounced,
    int Rejected,
    int Complained,
    IReadOnlyList<BounceEntry> Recent
);

/// <summary>
/// Supresión de una oficina enmascarada. <see cref="Id"/> sirve para levantarla; <see cref="LiftableByOperator"/>: solo
/// las de rebote.
/// </summary>
public sealed record SuppressionEntrySummary(
    Guid Id,
    string MaskedAddress,
    string Reason,
    DateTime AddedAtUtc,
    bool Automatic,
    bool LiftableByOperator
);

/// <summary>Proveedor de correo del sistema (NEW-PMS-01). Nunca la contraseña, el cifrado ni el usuario SMTP.</summary>
public sealed record SystemEmailProviderView(
    string ProviderCode,
    string DisplayName,
    string ProviderType,
    string? Host,
    int? Port,
    bool UseTls,
    string FromAddressDefault,
    string? FromDisplayNameDefault,
    int RateLimitPerMinute,
    int? BulkRateLimitPerMinute,
    bool Enabled,
    bool CredentialsConfigured,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc
);

/// <summary>
/// Un proveedor del sistema para editarlo: sin la contraseña ni su cifrado; solo si hay contraseña guardada y el usuario
/// SMTP enmascarado. De la llave de consulta de SMTP2GO, si está guardada y sus últimos 4.
/// </summary>
public sealed record SystemEmailProviderDetail(
    string ProviderCode,
    string DisplayName,
    string ProviderType,
    string? Host,
    int? Port,
    bool UseTls,
    string FromAddressDefault,
    string? FromDisplayNameDefault,
    int RateLimitPerMinute,
    int? BulkRateLimitPerMinute,
    bool Enabled,
    bool HasPassword,
    string? MaskedUsername,
    bool HasActivityApiKey,
    string? ActivityApiKeyHint,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc
);

/// <summary>Usuario SMTP enmascarado: correo como en <c>EmailAddressMask</c>; otro texto, primera y última letra.</summary>
public static class SmtpUsernameMask
{
    public static string? Mask(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;

        var trimmed = username.Trim();
        if (trimmed.Contains('@'))
            return Feedback.EmailAddressMask.Mask(trimmed);
        return trimmed.Length <= 2 ? "***" : $"{trimmed[0]}***{trimmed[^1]}";
    }
}
