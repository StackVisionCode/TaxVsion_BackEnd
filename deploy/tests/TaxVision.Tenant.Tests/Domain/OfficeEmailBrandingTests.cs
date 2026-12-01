using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Tests.Domain;

/// <summary>
/// SCR-PB: la marca de correo de la oficina son datos validados (sin HTML). Colores con contraste mínimo, textos
/// planos con longitud máxima y una versión creciente para concurrencia y para la proyección de Scribe.
/// </summary>
public sealed class OfficeEmailBrandingTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static OfficeEmailBrandingDraft Draft(
        string? signature = null,
        string? footer = null,
        string? primary = null,
        string? accent = null
    ) =>
        new(
            PrimaryColor: primary,
            AccentColor: accent,
            HeaderStyle: EmailHeaderStyle.LogoAndName,
            ShowPhone: true,
            ShowEmail: false,
            ShowWebsite: false,
            ShowBookingLink: false,
            ShowAddress: true,
            SignatureLine: signature,
            FooterNote: footer
        );

    [Theory]
    [InlineData("<b>The team</b>")]
    [InlineData("Line one\nline two")]
    [InlineData("Click <a href=x>here</a>")]
    public void Rejects_text_with_markup(string signature)
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);

        var result = branding.Update(Draft(signature: signature), Actor, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("EmailBranding.InvalidCharacters", result.Error.Code);
    }

    [Fact]
    public void Rejects_text_over_the_limit()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);

        var result = branding.Update(Draft(footer: new string('a', 301)), Actor, Now);

        Assert.Equal("EmailBranding.TextTooLong", result.Error.Code);
    }

    [Fact]
    public void Footer_note_allows_up_to_three_line_breaks()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);

        Assert.True(branding.Update(Draft(footer: "a\nb\nc\nd"), Actor, Now).IsSuccess);
        Assert.Equal(
            "EmailBranding.InvalidCharacters",
            branding.Update(Draft(footer: "a\nb\nc\nd\ne"), Actor, Now).Error.Code
        );
    }

    [Fact]
    public void Version_increases_on_every_change()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);

        branding.Update(Draft(signature: "The team at Acme"), Actor, Now);
        var first = branding.Version;
        branding.Update(Draft(signature: "Acme Tax"), Actor, Now);

        Assert.Equal(1, first);
        Assert.Equal(2, branding.Version);
    }

    [Fact]
    public void Same_values_do_not_change_the_version()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);
        branding.Update(Draft(signature: "Acme Tax"), Actor, Now);

        var again = branding.Update(Draft(signature: "Acme Tax"), Actor, Now);

        Assert.False(again.Value);
        Assert.Equal(1, branding.Version);
    }

    [Fact]
    public void Reset_returns_to_defaults()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);
        branding.Update(Draft(signature: "Acme Tax", primary: "#1E466B"), Actor, Now);

        branding.Reset(Actor, Now);

        Assert.Null(branding.SignatureLine);
        Assert.Null(branding.PrimaryColor);
        Assert.Equal(EmailHeaderStyle.LogoAndName, branding.HeaderStyle);
        Assert.True(branding.ShowAddress);
        Assert.Equal(2, branding.Version);
    }

    [Fact]
    public void Low_contrast_primary_is_rejected()
    {
        var branding = OfficeEmailBranding.CreateDefault(TenantId);

        // Amarillo claro con texto blanco en el botón: ilegible.
        var result = branding.Update(Draft(primary: "#FFE680"), Actor, Now);

        Assert.Equal("EmailBranding.LowContrast", result.Error.Code);
    }

    [Fact]
    public void Invalid_color_is_rejected()
    {
        var result = OfficeEmailBranding.CreateDefault(TenantId).Update(Draft(accent: "red"), Actor, Now);

        Assert.Equal("EmailBranding.InvalidColor", result.Error.Code);
    }
}
