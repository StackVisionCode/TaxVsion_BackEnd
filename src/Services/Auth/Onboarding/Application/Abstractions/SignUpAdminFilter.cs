using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.Abstractions;

/// <summary>Vistas de la lista de altas: todas las cobradas sin terminar, o una sola etapa (<see cref="PaidSignUpStage"/>).</summary>
public enum SignUpAdminView
{
    Unfinished,
    WaitingForCustomer,
    LinkExpired,
    SettingUp,
    NeedsReview,
}

/// <param name="Search">Parte del correo, del nombre de la oficina o de su dirección web.</param>
public sealed record SignUpAdminFilter(
    TenantOnboardingStatus? Status,
    SignUpAdminView? View,
    string? Search,
    DateTime NowUtc,
    int Page,
    int PageSize
);

/// <summary>Cuántas altas cobradas sin terminar hay en cada etapa.</summary>
public sealed record PaidSignUpCounts(int WaitingForCustomer, int LinkExpired, int SettingUp, int NeedsReview);
