using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Domain;

/// <summary>Lista cerrada de formularios oficiales: por el título interno del PDF o por el nombre del documento.</summary>
public sealed class OfficialFormCatalogTests
{
    [Theory]
    [InlineData("2025 Form 1040")]
    [InlineData("Form 1040-SR (2025)")]
    [InlineData("Form 1040-X")]
    public void Title_of_a_1040_is_recognized(string title) =>
        Assert.Equal(OfficialFormHint.Form1040Family, OfficialFormCatalog.Detect(title, "Return.pdf"));

    [Theory]
    [InlineData("Form 8879 (Rev. December 2026)")]
    [InlineData("Form 8878")]
    public void Title_of_an_8879_is_recognized(string title) =>
        Assert.Equal(OfficialFormHint.Form8878Or8879, OfficialFormCatalog.Detect(title, null));

    [Fact]
    public void Document_name_with_8453_is_recognized() =>
        Assert.Equal(OfficialFormHint.Form8453, OfficialFormCatalog.Detect(null, "Smith 8453.pdf"));

    [Fact]
    public void E_file_authorization_that_names_the_1040_is_not_a_paper_return() =>
        Assert.Equal(
            OfficialFormHint.Form8878Or8879,
            OfficialFormCatalog.Detect("IRS e-file Signature Authorization - Form 8879 for Form 1040", null)
        );

    [Fact]
    public void Title_wins_over_the_document_name() =>
        Assert.Equal(OfficialFormHint.Form8453, OfficialFormCatalog.Detect("Form 8453", "Form 1040 copy"));

    [Fact]
    public void Unknown_title_and_name_yield_no_hint() =>
        Assert.Null(OfficialFormCatalog.Detect("Engagement letter", "Engagement letter 2025.pdf"));

    [Theory]
    [InlineData("Form W-9")]
    [InlineData("Form 1099-NEC")]
    [InlineData("Form 941")]
    [InlineData("Invoice 104012")]
    [InlineData("21040 receipt")]
    public void Only_the_listed_forms_are_recognized(string name) =>
        Assert.Null(OfficialFormCatalog.Detect(null, name));
}
