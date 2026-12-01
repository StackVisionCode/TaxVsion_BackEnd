using TaxVision.Tenant.Application.Brands;
using TaxVision.Tenant.Domain.Brands;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Tests.Domain;

/// <summary>SCR-PB: la superficie <c>email</c> de la marca se configura; el correo solo muestra logos PNG o JPEG.</summary>
public sealed class EmailBrandSurfaceTests
{
    [Fact]
    public void Email_surface_is_configurable()
    {
        Assert.True(BrandSurfaces.TryParseConfigurable("email", out var surface));
        Assert.Equal(BrandSurface.Email, surface);
    }

    [Fact]
    public void Email_surface_rejects_svg_and_favicon()
    {
        var brand = TenantBrand.Create(Guid.NewGuid(), BrandSurface.Email, DateTime.UtcNow);

        var svg = brand.SetAssetPending(
            BrandAssetKey.Logo,
            Guid.NewGuid(),
            "image/svg+xml",
            100,
            null,
            null,
            DateTime.UtcNow
        );
        var favicon = brand.SetAssetPending(
            BrandAssetKey.Favicon,
            Guid.NewGuid(),
            "image/png",
            100,
            null,
            null,
            DateTime.UtcNow
        );
        var png = brand.SetAssetPending(
            BrandAssetKey.Logo,
            Guid.NewGuid(),
            "image/png",
            100,
            null,
            null,
            DateTime.UtcNow
        );

        Assert.Equal("TenantBrand.Asset.EmailSurface", svg.Error.Code);
        Assert.Equal("TenantBrand.Asset.EmailSurface", favicon.Error.Code);
        Assert.True(png.IsSuccess);
    }
}
