using TaxVision.Auth.Domain.TenantDomains;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// Fase A2 — validación de formato (etiqueta DNS) y de la blocklist de subdominios
/// reservados. La unicidad real la garantiza el índice único de BD (fuera de alcance
/// de un test de dominio puro).
/// </summary>
public sealed class SubdomainSlugTests
{
    [Theory]
    [InlineData("oficina1")]
    [InlineData("mi-oficina")]
    [InlineData("abc")]
    [InlineData("a1b2c3")]
    public void Valid_slugs_are_accepted(string slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsSuccess);
        Assert.Equal(slug, result.Value.Value);
    }

    [Fact]
    public void Slug_is_normalized_to_lowercase_and_trimmed()
    {
        var result = SubdomainSlug.Create("  MiOficina  ");

        Assert.True(result.IsSuccess);
        Assert.Equal("mioficina", result.Value.Value);
    }

    [Theory]
    [InlineData("ab")] // muy corto (&lt;3)
    [InlineData("")]
    [InlineData(null)]
    public void Too_short_slugs_are_rejected(string? slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugLength", result.Error.Code);
    }

    [Fact]
    public void Too_long_slug_is_rejected()
    {
        var result = SubdomainSlug.Create(new string('a', 64));

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugLength", result.Error.Code);
    }

    [Theory]
    [InlineData("-oficina")] // guion inicial
    [InlineData("oficina-")] // guion final
    [InlineData("mi_oficina")] // guion bajo no permitido
    [InlineData("oficina uno")] // espacio
    [InlineData("oficina.uno")] // punto
    public void Malformed_slugs_are_rejected(string slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugInvalid", result.Error.Code);
    }

    [Fact]
    public void Punycode_prefixed_slug_is_rejected()
    {
        var result = SubdomainSlug.Create("xn--ofic-1na");

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugInvalid", result.Error.Code);
    }

    [Theory]
    [InlineData("www")]
    [InlineData("api")]
    [InlineData("admin")]
    [InlineData("client")]
    [InlineData("billing")]
    [InlineData("staging")]
    [InlineData("turn")]
    public void Reserved_slugs_are_rejected(string slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugReserved", result.Error.Code);
    }

    // Lista de la industria: fiscal, gobierno, competidores, marcas propias, homoglifos y patrones por estado.
    [Theory]
    [InlineData("irs-gov")]
    [InlineData("irsgov")]
    [InlineData("lrs-gov")]
    [InlineData("tax0ffix")]
    [InlineData("turbotax")]
    [InlineData("turb0tax")]
    [InlineData("karbon")]
    [InlineData("carbon")]
    [InlineData("taxdome")]
    [InlineData("console")]
    [InlineData("refund")]
    [InlineData("efile")]
    [InlineData("autodiscover")]
    [InlineData("nytax")]
    [InlineData("tax-ca")]
    [InlineData("flrevenue")]
    [InlineData("my-taxoffix-store")]
    [InlineData("bestturbotaxhelp")]
    [InlineData("irs-refund-center")]
    [InlineData("smith-official")]
    [InlineData("www-smith")]
    [InlineData("smith-login")]
    public void Industry_reserved_slugs_are_rejected(string slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugReserved", result.Error.Code);
    }

    [Theory]
    [InlineData("smith-tax")]
    [InlineData("garcia-tax-services")]
    [InlineData("lopez-income-tax")]
    [InlineData("miami-tax-pros")]
    [InlineData("rivera-cpa")]
    [InlineData("maria-impuestos")]
    [InlineData("acme-accounting")]
    public void Ordinary_office_names_are_accepted(string slug)
    {
        Assert.True(SubdomainSlug.Create(slug).IsSuccess);
    }

    [Theory]
    [InlineData("1040x")]
    [InlineData("123office")]
    [InlineData("smith--tax")]
    public void Slugs_must_start_with_a_letter_and_avoid_double_hyphens(string slug)
    {
        var result = SubdomainSlug.Create(slug);

        Assert.True(result.IsFailure);
        Assert.Equal("TenantDomain.SlugInvalid", result.Error.Code);
    }

    // Datos ya guardados: solo se revisa la forma DNS, no la lista nueva.
    [Theory]
    [InlineData("1040-tax")]
    [InlineData("irs")]
    public void Accepted_slugs_from_existing_data_only_check_the_format(string slug)
    {
        Assert.True(SubdomainSlug.FromAccepted(slug).IsSuccess);
        Assert.True(SubdomainSlug.FromAccepted("bad_slug").IsFailure);
    }
}
