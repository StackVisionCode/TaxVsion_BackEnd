namespace TaxVision.Auth.Domain.Tenants;

/// <summary>Aplicación para la que se abre una sesión. Se deriva de la superficie y del actor; nunca del cliente.</summary>
public enum ClientApplication
{
    CrmWeb,
    ClientPortal,
    ClientMobile,
    CrmMobile,
    PlatformSupport,
    PlatformConsole,
    OfficeAccount,
}
