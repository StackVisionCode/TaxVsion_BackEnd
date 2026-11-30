namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Aplicación para la que Auth emitió el access token (claim <see cref="ClaimName"/>), derivada de la superficie y del
/// actor. Valores internos: no se traducen. Un token sin el claim es anterior a su despliegue.
/// </summary>
public static class AccessApplication
{
    public const string ClaimName = "app";

    public const string CrmWeb = "crm_web";
    public const string ClientPortal = "client_portal";
    public const string ClientMobile = "client_mobile";
    public const string CrmMobile = "crm_mobile";
    public const string PlatformSupport = "platform_support";
    public const string PlatformConsole = "platform_console";
    public const string OfficeAccount = "office_account";
}
