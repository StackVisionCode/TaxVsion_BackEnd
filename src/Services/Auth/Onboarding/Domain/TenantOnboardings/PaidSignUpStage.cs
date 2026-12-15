namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>Dónde quedó un alta ya cobrada cuya oficina todavía no está lista.</summary>
public enum PaidSignUpStage
{
    /// <summary>Tiene un enlace vigente y falta que el comprador registre su oficina.</summary>
    WaitingForCustomer,

    /// <summary>El enlace venció: el comprador no puede seguir hasta recibir otro.</summary>
    LinkExpired,

    /// <summary>La oficina se está preparando o espera su próximo reintento automático.</summary>
    SettingUp,

    /// <summary>Los reintentos no alcanzaron: decide una persona.</summary>
    NeedsReview,
}
