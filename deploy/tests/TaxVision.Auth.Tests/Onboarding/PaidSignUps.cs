using System.Security.Cryptography;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Domain.ValueObjects;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>Altas cobradas en cada punto del camino.</summary>
internal static class PaidSignUps
{
    public static TenantOnboarding LinkSent(DateTime paidAtUtc, long amountCents = 12_900)
    {
        var onboarding = OnboardingTestFactory.NewOnboarding(paidAtUtc);
        onboarding.MarkPaymentProcessing(Guid.NewGuid(), "pi_paid");
        onboarding.MarkPaymentCompleted("pi_paid", paidAtUtc);
        onboarding.RecordSettledAmount(amountCents, "USD");
        // El hash es único en la base: uno por alta.
        var hash = Convert.ToHexStringLower(SHA256.HashData(onboarding.Id.ToByteArray()));
        onboarding.SetRegistrationToken(RegistrationTokenHash.Create(hash).Value, paidAtUtc.AddDays(7));
        return onboarding;
    }

    public static TenantOnboarding Expired(DateTime paidAtUtc)
    {
        var onboarding = LinkSent(paidAtUtc);
        onboarding.MarkExpired();
        return onboarding;
    }

    public static TenantOnboarding SettingUp(DateTime startedAtUtc)
    {
        var onboarding = LinkSent(startedAtUtc);
        onboarding.StartProvisioning(
            "Castillo Tax",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "xunit",
            startedAtUtc
        );
        return onboarding;
    }

    public static TenantOnboarding Failed(DateTime startedAtUtc)
    {
        var onboarding = SettingUp(startedAtUtc);
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "boom");
        return onboarding;
    }

    public static TenantOnboarding InReview(DateTime startedAtUtc)
    {
        var onboarding = Failed(startedAtUtc);
        onboarding.MarkManualReview("escalated");
        return onboarding;
    }
}
