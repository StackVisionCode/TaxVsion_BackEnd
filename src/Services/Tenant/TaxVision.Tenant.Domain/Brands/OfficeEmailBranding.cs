using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Tenant.Domain.ValueObjects;

namespace TaxVision.Tenant.Domain.Brands;

/// <summary>
/// Marca de correo de la oficina (SCR-PB): valores estructurados que el layout de la plataforma pinta. Nunca HTML
/// (INV-9): colores <c>#RRGGBB</c> con contraste mínimo y textos planos con longitud máxima. El logo vive en
/// <see cref="TenantBrand"/> (superficie <c>Email</c>). Una fila por oficina; <see cref="Version"/> sube con cada
/// cambio, sirve de concurrencia y ordena la proyección de Scribe.
/// </summary>
public sealed class OfficeEmailBranding : TenantEntity
{
    public const int SignatureLineMaxLength = 120;
    public const int FooterNoteMaxLength = 300;
    public const int FooterNoteMaxLineBreaks = 3;
    public const double MinContrast = ColorContrast.Minimum;

    private const string White = "#FFFFFF";

    private OfficeEmailBranding() { }

    public string? PrimaryColor { get; private set; }
    public string? AccentColor { get; private set; }
    public EmailHeaderStyle HeaderStyle { get; private set; }
    public bool ShowPhone { get; private set; }
    public bool ShowEmail { get; private set; }
    public bool ShowWebsite { get; private set; }
    public bool ShowBookingLink { get; private set; }
    public bool ShowAddress { get; private set; }
    public string? SignatureLine { get; private set; }
    public string? FooterNote { get; private set; }
    public long Version { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? UpdatedBy { get; private set; }

    /// <summary>Sin marca guardada: el diseño de la plataforma (versión 0).</summary>
    public static OfficeEmailBranding CreateDefault(Guid tenantId)
    {
        var branding = new OfficeEmailBranding { Id = Guid.NewGuid() };
        branding.SetTenant(tenantId);
        branding.ApplyDefaults();
        return branding;
    }

    /// <summary>Aplica el estado pedido. Devuelve false si no cambió nada (no sube la versión).</summary>
    public Result<bool> Update(OfficeEmailBrandingDraft draft, Guid actorUserId, DateTime nowUtc)
    {
        var valid = Validate(draft);
        if (valid.IsFailure)
            return Result.Failure<bool>(valid.Error);
        var normalized = Normalize(draft);
        if (normalized == Snapshot())
            return Result.Success(false);

        Apply(normalized);
        Touch(actorUserId, nowUtc);
        return Result.Success(true);
    }

    /// <summary>Vuelve al diseño por defecto. Sube la versión para que Scribe lo proyecte.</summary>
    public void Reset(Guid actorUserId, DateTime nowUtc)
    {
        ApplyDefaults();
        Touch(actorUserId, nowUtc);
    }

    public OfficeEmailBrandingDraft Snapshot() =>
        new(
            PrimaryColor,
            AccentColor,
            HeaderStyle,
            ShowPhone,
            ShowEmail,
            ShowWebsite,
            ShowBookingLink,
            ShowAddress,
            SignatureLine,
            FooterNote
        );

    private static Result Validate(OfficeEmailBrandingDraft draft)
    {
        var primary = ValidateColor(draft.PrimaryColor, "primary color");
        if (primary.IsFailure)
            return primary;
        var accent = ValidateColor(draft.AccentColor, "accent color");
        if (accent.IsFailure)
            return accent;
        if (!Enum.IsDefined(draft.HeaderStyle))
            return Result.Failure(OfficeEmailBrandingErrors.InvalidCharacters("header style"));
        var signature = ValidateText(draft.SignatureLine, "signature line", SignatureLineMaxLength, maxLineBreaks: 0);
        return signature.IsFailure
            ? signature
            : ValidateText(draft.FooterNote, "footer note", FooterNoteMaxLength, FooterNoteMaxLineBreaks);
    }

    // Formato #RRGGBB y contraste 4,5:1 contra blanco (texto del botón y fondo del correo).
    private static Result ValidateColor(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Result.Success();
        var color = HexColor.Create(value);
        if (color.IsFailure)
            return Result.Failure(OfficeEmailBrandingErrors.InvalidColor(field));
        var ratio = ColorContrast.Ratio(color.Value.Value, White);
        return ratio < MinContrast
            ? Result.Failure(OfficeEmailBrandingErrors.LowContrast(field, ratio))
            : Result.Success();
    }

    // Texto plano: sin etiquetas ni caracteres de control; saltos de línea solo donde se permiten.
    private static Result ValidateText(string? value, string field, int max, int maxLineBreaks)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Result.Success();
        var text = value.Trim().ReplaceLineEndings("\n");
        if (text.Length > max)
            return Result.Failure(OfficeEmailBrandingErrors.TextTooLong(field, max));
        return IsPlainText(text, maxLineBreaks)
            ? Result.Success()
            : Result.Failure(OfficeEmailBrandingErrors.InvalidCharacters(field));
    }

    private static bool IsPlainText(string text, int maxLineBreaks)
    {
        var breaks = 0;
        foreach (var c in text)
        {
            if (c == '\n')
                breaks++;
            else if (c is '<' or '>' || char.IsControl(c))
                return false;
        }
        return breaks <= maxLineBreaks;
    }

    private static OfficeEmailBrandingDraft Normalize(OfficeEmailBrandingDraft draft) =>
        draft with
        {
            PrimaryColor = NormalizeColor(draft.PrimaryColor),
            AccentColor = NormalizeColor(draft.AccentColor),
            SignatureLine = NormalizeText(draft.SignatureLine),
            FooterNote = NormalizeText(draft.FooterNote),
        };

    private static string? NormalizeColor(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ReplaceLineEndings("\n");

    private void Apply(OfficeEmailBrandingDraft draft)
    {
        PrimaryColor = draft.PrimaryColor;
        AccentColor = draft.AccentColor;
        HeaderStyle = draft.HeaderStyle;
        ShowPhone = draft.ShowPhone;
        ShowEmail = draft.ShowEmail;
        ShowWebsite = draft.ShowWebsite;
        ShowBookingLink = draft.ShowBookingLink;
        ShowAddress = draft.ShowAddress;
        SignatureLine = draft.SignatureLine;
        FooterNote = draft.FooterNote;
    }

    private void ApplyDefaults() =>
        Apply(new(null, null, EmailHeaderStyle.LogoAndName, false, false, false, false, true, null, null));

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        Version++;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
