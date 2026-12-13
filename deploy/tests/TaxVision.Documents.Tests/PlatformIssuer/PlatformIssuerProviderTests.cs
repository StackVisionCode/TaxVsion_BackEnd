using BuildingBlocks.Platform;
using Microsoft.Extensions.Options;
using TaxVision.Documents.Infrastructure.PlatformIssuer;
using Xunit;

namespace TaxVision.Documents.Tests.PlatformIssuer;

public sealed class PlatformIssuerProviderTests
{
    private static readonly PlatformSettingsSnapshot Base = new(
        3,
        "TaxOffix",
        "TaxOffix LLC",
        "taxoffix.io",
        "api.taxoffix.io",
        "support@taxoffix.io",
        "sales@taxoffix.io"
    );

    private static PlatformIssuerProvider Provider(
        PlatformSettingsSnapshot settings,
        PlatformIssuerOptions? options = null
    ) => new(Options.Create(options ?? new PlatformIssuerOptions()), new Fixed(settings));

    [Fact]
    public void Receipts_take_address_and_phone_from_the_platform_settings()
    {
        var settings = Base with
        {
            Contact = new PlatformContactInfo(
                "info@taxoffix.io",
                "+17282150020",
                new PlatformPostalAddress("7901 4th St N", "Suite 300", "St. Petersburg", "FL", "33702", "US")
            ),
        };

        var issuer = Provider(settings, new PlatformIssuerOptions { AddressLine1 = "Old street", Phone = "000" })
            .GetSnapshot();

        Assert.Equal("7901 4th St N, Suite 300", issuer.AddressLine1);
        Assert.Equal("St. Petersburg", issuer.City);
        Assert.Equal("FL", issuer.State);
        Assert.Equal("33702", issuer.PostalCode);
        Assert.Equal("US", issuer.Country);
        Assert.Equal("(728) 215-0020", issuer.Phone);
        Assert.Equal("sales@taxoffix.io", issuer.Email);
    }

    [Fact]
    public void Without_a_platform_address_the_config_still_applies()
    {
        var issuer = Provider(
                Base,
                new PlatformIssuerOptions
                {
                    AddressLine1 = "1 Main St",
                    City = "Tampa",
                    State = "FL",
                    PostalCode = "33601",
                    Phone = "(813) 555-0100",
                }
            )
            .GetSnapshot();

        Assert.Equal("1 Main St", issuer.AddressLine1);
        Assert.Equal("Tampa", issuer.City);
        Assert.Equal("(813) 555-0100", issuer.Phone);
    }

    [Fact]
    public void Receipts_take_the_tax_id_loaded_in_the_console()
    {
        // PW-27: el EIN de la plataforma se carga en la consola y gana sobre la config.
        var issuer = Provider(Base with { TaxId = "12-3456789" }, new PlatformIssuerOptions { TaxId = "" })
            .GetSnapshot();

        Assert.Equal("12-3456789", issuer.TaxId);
    }

    private sealed class Fixed(PlatformSettingsSnapshot current) : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } = current;
    }
}
