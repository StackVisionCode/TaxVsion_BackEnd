namespace TaxVision.Auth.Application.Common;

/// <summary>Cómo aparece una oficina en el selector, siempre tras la contraseña (APP-022, APP-023).</summary>
public enum OfficeAvailability
{
    Available,
    Grace,
    ApplicationNotIncluded,
    OfficePaused,
}
