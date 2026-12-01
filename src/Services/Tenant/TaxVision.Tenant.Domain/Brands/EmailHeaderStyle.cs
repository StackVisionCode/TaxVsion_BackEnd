namespace TaxVision.Tenant.Domain.Brands;

/// <summary>Cabecera del correo de la oficina. Sin logo utilizable se pinta el nombre.</summary>
public enum EmailHeaderStyle
{
    LogoAndName,
    LogoOnly,
    NameOnly,
}
