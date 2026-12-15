using System.Linq.Expressions;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Infrastructure.Persistence.Repositories;

/// <summary>Las etapas de <see cref="TenantOnboarding.PaidStageAt"/> como filtros de base; una prueba compara las dos.</summary>
internal static class PaidSignUpFilters
{
    private static readonly TenantOnboardingStatus[] UnfinishedStatuses =
    [
        TenantOnboardingStatus.PaymentCompleted,
        TenantOnboardingStatus.RegistrationPending,
        TenantOnboardingStatus.Expired,
        TenantOnboardingStatus.Provisioning,
        TenantOnboardingStatus.ProvisioningFailed,
        TenantOnboardingStatus.ManualReview,
    ];

    public static Expression<Func<TenantOnboarding, bool>> For(SignUpAdminView view, DateTime nowUtc) =>
        view switch
        {
            SignUpAdminView.WaitingForCustomer => onboarding =>
                onboarding.PaymentCompletedAtUtc != null
                && (
                    onboarding.Status == TenantOnboardingStatus.PaymentCompleted
                    || (
                        onboarding.Status == TenantOnboardingStatus.RegistrationPending
                        && (
                            onboarding.RegistrationTokenExpiresAtUtc == null
                            || onboarding.RegistrationTokenExpiresAtUtc > nowUtc
                        )
                    )
                ),
            SignUpAdminView.LinkExpired => onboarding =>
                onboarding.PaymentCompletedAtUtc != null
                && (
                    onboarding.Status == TenantOnboardingStatus.Expired
                    || (
                        onboarding.Status == TenantOnboardingStatus.RegistrationPending
                        && onboarding.RegistrationTokenExpiresAtUtc <= nowUtc
                    )
                ),
            SignUpAdminView.SettingUp => onboarding =>
                onboarding.PaymentCompletedAtUtc != null
                && (
                    onboarding.Status == TenantOnboardingStatus.Provisioning
                    || onboarding.Status == TenantOnboardingStatus.ProvisioningFailed
                ),
            SignUpAdminView.NeedsReview => onboarding =>
                onboarding.PaymentCompletedAtUtc != null && onboarding.Status == TenantOnboardingStatus.ManualReview,
            _ => onboarding =>
                onboarding.PaymentCompletedAtUtc != null && UnfinishedStatuses.Contains(onboarding.Status),
        };
}
