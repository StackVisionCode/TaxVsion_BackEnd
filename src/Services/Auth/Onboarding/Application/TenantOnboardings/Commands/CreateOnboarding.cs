using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;

public sealed record CreateOnboardingCommand(
    string Email,
    string FirstName,
    string LastName,
    string? Phone,
    Guid PlanId,
    Guid EmailVerificationChallengeId,
    string? BillingCycle = null,
    bool AutoRenew = false,
    string? TimeZoneId = null,
    // PRC-08: idioma del registro en el landing (en | es). Opcional.
    string? Language = null,
    // D-65: texto exacto de la casilla, IP y navegador; solo cuenta si AutoRenew.
    AutoRenewConsent? AutoRenewConsent = null,
    // PW-24 (D-20): los Términos se aceptan aquí, antes del pago: versión, IP y navegador.
    bool TermsAccepted = false,
    Guid? TermsVersionId = null,
    string? AcceptedFromIp = null,
    string? UserAgent = null
);

public sealed record CreateOnboardingResponse(Guid OnboardingId, string Email, Guid PlanId);

/// <summary>
/// PayFlow (Fase 9) — UoW #1 del plan: persiste el comprador + plan elegido, ANTES de crear el
/// checkout. Requiere prueba de que el email ya fue verificado por OTP (Fase 5) — el caller pasa
/// el <see cref="CreateOnboardingCommand.EmailVerificationChallengeId"/> que obtuvo al verificar,
/// en vez de que este handler intente resolver "el challenge verificado más reciente para este
/// email" (esa consulta no existe hoy en <see cref="IEmailVerificationChallengeRepository"/> y
/// agregarla sería una superficie nueva no pedida por esta fase).
/// </summary>
public static class CreateOnboardingHandler
{
    public static async Task<Result<CreateOnboardingResponse>> Handle(
        CreateOnboardingCommand command,
        IEmailVerificationChallengeRepository challenges,
        ITenantOnboardingRepository onboardings,
        ITermsVersionRepository termsVersions,
        IUnitOfWork unitOfWork,
        IOnboardingMetrics metrics,
        CancellationToken ct
    )
    {
        var challenge = await challenges.GetByIdAsync(command.EmailVerificationChallengeId, ct);
        if (challenge is null)
            return Result.Failure<CreateOnboardingResponse>(
                new Error("Onboarding.ChallengeNotFound", "Email verification challenge not found.")
            );

        if (!string.Equals(challenge.Email, command.Email, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<CreateOnboardingResponse>(
                new Error("Onboarding.ChallengeEmailMismatch", "The verification challenge does not match this email.")
            );

        if (challenge.VerifiedAtUtc is null)
            return Result.Failure<CreateOnboardingResponse>(
                new Error("Onboarding.EmailNotVerified", "This email has not been verified yet.")
            );

        var nowUtc = DateTime.UtcNow;
        var terms = await AcceptedTermsAsync(command, termsVersions, nowUtc, ct);
        if (terms.IsFailure)
            return Result.Failure<CreateOnboardingResponse>(terms.Error);

        var result = TenantOnboarding.Create(
            command.Email,
            challenge.VerifiedAtUtc.Value,
            command.PlanId,
            command.FirstName,
            command.LastName,
            command.Phone,
            nowUtc,
            command.BillingCycle,
            command.AutoRenew,
            command.TimeZoneId,
            command.Language,
            command.AutoRenewConsent,
            terms.Value
        );
        if (result.IsFailure)
            return Result.Failure<CreateOnboardingResponse>(result.Error);

        var onboarding = result.Value;
        await onboardings.AddAsync(onboarding, ct);
        await unitOfWork.SaveChangesAsync(ct);
        metrics.RecordStarted();

        return Result.Success(new CreateOnboardingResponse(onboarding.Id, onboarding.Email, onboarding.PlanId));
    }

    // PW-24 (D-20): Términos de servicio vigentes aceptados antes de crear el alta y cobrar.
    private static async Task<Result<OnboardingTermsAcceptance>> AcceptedTermsAsync(
        CreateOnboardingCommand command,
        ITermsVersionRepository termsVersions,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (!command.TermsAccepted || command.TermsVersionId is not { } versionId)
            return Result.Failure<OnboardingTermsAcceptance>(
                new Error("Onboarding.TermsNotAccepted", "Terms must be accepted.")
            );

        var version = await termsVersions.GetByIdAsync(versionId, ct);
        if (version is null || version.Kind != TermsKind.TermsOfService)
            return Result.Failure<OnboardingTermsAcceptance>(
                new Error("TermsVersion.NotFound", "The terms version was not found.")
            );

        var hash = Registration.Commands.CompleteOnboardingRegistrationHandler.ValidateTermsVersionIsCurrent(
            version,
            nowUtc
        );
        return hash.IsFailure
            ? Result.Failure<OnboardingTermsAcceptance>(hash.Error)
            : Result.Success(
                new OnboardingTermsAcceptance(version.Id, hash.Value, command.AcceptedFromIp, command.UserAgent)
            );
    }
}
