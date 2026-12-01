using TaxVision.Scribe.Application.Templates.BaseLayouts;
using TaxVision.Scribe.Application.Templates.Validation;

namespace TaxVision.Scribe.Tests.Templates.BaseLayouts;

/// <summary>SCR-PB: el <c>tenant-base</c> con la marca de la oficina sigue siendo seguro y conserva el cuerpo.</summary>
public sealed class TenantBaseBrandLayoutTests
{
    [Fact]
    public void Tenant_layout_passes_the_safety_validator()
    {
        var outcome = new EmailHtmlSafetyValidator().Validate(BaseLayoutHtml.TenantBaseV2);

        Assert.True(outcome.IsAcceptable, string.Join(", ", outcome.Errors.Select(e => e.Message)));
    }

    [Fact]
    public void Tenant_layout_keeps_the_body_placeholder()
    {
        Assert.Contains("{{ body | raw }}", BaseLayoutHtml.TenantBaseV2);
        Assert.DoesNotContain("brand_signature_line | raw", BaseLayoutHtml.TenantBaseV2);
    }
}
