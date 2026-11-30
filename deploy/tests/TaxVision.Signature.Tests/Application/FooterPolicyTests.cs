using TaxVision.Signature.Application.Sealing;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Application;

/// <summary>Orden: documento (o plantilla copiada) → formulario detectado → oficina → plataforma.</summary>
public sealed class FooterPolicyTests
{
    [Fact]
    public void Explicit_document_mode_wins() =>
        Assert.Equal(
            FooterMode.Compact,
            FooterPolicy.Resolve(FooterMode.Compact, OfficialFormHint.Form1040Family, FooterMode.None)
        );

    [Fact]
    public void Template_mode_copied_to_the_document_wins_over_the_detected_form() =>
        Assert.Equal(
            FooterMode.Compact,
            FooterPolicy.Resolve(FooterMode.Compact, OfficialFormHint.Form8878Or8879, null)
        );

    [Theory]
    [InlineData(OfficialFormHint.Form1040Family)]
    [InlineData(OfficialFormHint.Form8453)]
    [InlineData(OfficialFormHint.Form8878Or8879)]
    public void Detected_official_form_defaults_to_none(OfficialFormHint hint) =>
        Assert.Equal(FooterMode.None, FooterPolicy.Resolve(null, hint, FooterMode.Compact));

    [Fact]
    public void Office_mode_applies_when_nothing_above_decides() =>
        Assert.Equal(FooterMode.None, FooterPolicy.Resolve(null, null, FooterMode.None));

    [Fact]
    public void Platform_default_is_compact() =>
        Assert.Equal(FooterMode.Compact, FooterPolicy.Resolve(null, null, null));
}
