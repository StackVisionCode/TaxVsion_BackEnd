using BuildingBlocks.Tenancy;

namespace TaxVision.Sms.Domain.Providers;

/// <summary>
/// CA-05 (D-88): número de la plataforma solo para códigos (firma, verificación, MFA). Su STOP no es de una oficina:
/// se guarda a nombre de la plataforma y solo corta ese número.
/// </summary>
public static class SmsCodeLine
{
    public static readonly Guid ConsentOwnerTenantId = PlatformTenant.Id;
}
