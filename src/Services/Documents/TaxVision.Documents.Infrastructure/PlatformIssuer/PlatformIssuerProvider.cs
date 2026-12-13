using BuildingBlocks.Platform;
using Microsoft.Extensions.Options;
using TaxVision.Documents.Application.Abstractions;

namespace TaxVision.Documents.Infrastructure.PlatformIssuer;

/// <summary>
/// Emisor de lo que factura la plataforma misma. Nombre legal, correo, web, dirección y teléfono salen de
/// PlatformSettings (Tenant), y también el Tax ID (PW-27, se carga en la consola); el logo va por config. Sin
/// dirección, teléfono o Tax ID en PlatformSettings se usan los de config.
/// </summary>
public sealed class PlatformIssuerProvider(IOptions<PlatformIssuerOptions> options, IPlatformSettings platform)
    : IPlatformIssuerProvider
{
    public IssuerSnapshot GetSnapshot()
    {
        var o = options.Value;
        var settings = platform.Current;
        var address = settings.Contact.Address;
        return new IssuerSnapshot(
            settings.LegalName,
            string.IsNullOrWhiteSpace(settings.TaxId) ? o.TaxId : settings.TaxId,
            address?.Street ?? o.AddressLine1,
            address?.City ?? o.City,
            address?.State ?? o.State,
            address?.PostalCode ?? o.PostalCode,
            address?.Country ?? o.Country,
            settings.Contact.PhoneDisplay ?? o.Phone,
            settings.BillingEmail,
            settings.Website,
            o.LogoDataUri,
            settings.BrandName
        );
    }
}
