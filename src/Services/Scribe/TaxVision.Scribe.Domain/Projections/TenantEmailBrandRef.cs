using BuildingBlocks.Domain;

namespace TaxVision.Scribe.Domain.Projections;

/// <summary>
/// SCR-PB: proyección local de la marca de correo de la oficina (Tenant es el dueño). Hermana de
/// <see cref="TenantProfileRef"/> y <see cref="TenantLogoRef"/>: el render no depende de que Tenant esté disponible.
/// Se ordena por <see cref="Version"/>; una versión menor o igual a la aplicada se ignora.
/// </summary>
public sealed class TenantEmailBrandRef : ITenantOwned
{
    public const int SignatureLineMaxLength = 120;
    public const int FooterNoteMaxLength = 300;

    private TenantEmailBrandRef() { }

    /// <summary>Solo para el <c>HasQueryFilter</c> de <c>ScribeDbContext</c>; EF nunca lo invoca.</summary>
    public void SetTenant(Guid tenantId) => TenantId = tenantId;

    public Guid TenantId { get; private set; }
    public long Version { get; private set; }
    public string? PrimaryColor { get; private set; }
    public string? AccentColor { get; private set; }
    public string HeaderStyle { get; private set; } = "LogoAndName";
    public bool ShowPhone { get; private set; }
    public bool ShowEmail { get; private set; }
    public bool ShowWebsite { get; private set; }
    public bool ShowBookingLink { get; private set; }
    public bool ShowAddress { get; private set; } = true;
    public string? SignatureLine { get; private set; }
    public string? FooterNote { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static TenantEmailBrandRef Create(Guid tenantId) => new() { TenantId = tenantId };

    /// <summary>Aplica el estado completo si la versión es nueva. Devuelve false si se ignoró.</summary>
    public bool Apply(TenantEmailBrandValues values, DateTime nowUtc)
    {
        if (values.Version <= Version)
            return false;

        Version = values.Version;
        PrimaryColor = Truncate(values.PrimaryColor, 7);
        AccentColor = Truncate(values.AccentColor, 7);
        HeaderStyle = string.IsNullOrWhiteSpace(values.HeaderStyle) ? "LogoAndName" : values.HeaderStyle;
        ShowPhone = values.ShowPhone;
        ShowEmail = values.ShowEmail;
        ShowWebsite = values.ShowWebsite;
        ShowBookingLink = values.ShowBookingLink;
        ShowAddress = values.ShowAddress;
        SignatureLine = Truncate(values.SignatureLine, SignatureLineMaxLength);
        FooterNote = Truncate(values.FooterNote, FooterNoteMaxLength);
        UpdatedAtUtc = nowUtc;
        return true;
    }

    public TenantEmailBrandValues ToValues() =>
        new(
            Version,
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

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Length > max ? value[..max]
        : value;
}
