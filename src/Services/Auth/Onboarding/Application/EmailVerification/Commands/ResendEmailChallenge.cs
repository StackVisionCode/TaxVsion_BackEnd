using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using Wolverine;

namespace TaxVision.Auth.Onboarding.Application.EmailVerification.Commands;

public sealed record ResendEmailChallengeCommand(Guid ChallengeId);

public static class ResendEmailChallengeHandler
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    public static async Task<Result> Handle(
        ResendEmailChallengeCommand command,
        IEmailVerificationChallengeRepository challenges,
        ILoginThrottler throttler,
        IOtpCodeGenerator otpGenerator,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        IMessageBus bus,
        IAccountTokenProtector tokenProtector,
        CancellationToken ct
    )
    {
        var challenge = await challenges.GetByIdAsync(command.ChallengeId, ct);
        if (challenge is null)
            return Result.Failure(
                new Error("Onboarding.ChallengeNotFound", "The verification challenge was not found.")
            );

        var throttleResult = await throttler.AuthorizeOnboardingResendAsync(command.ChallengeId, ct);
        if (throttleResult.IsFailure)
            return throttleResult;

        var now = DateTime.UtcNow;
        var otpCode = otpGenerator.Generate();
        var result = challenge.Resend(otpCode, now, Ttl);
        if (result.IsFailure)
            return result;

        await unitOfWork.SaveChangesAsync(ct);
        // SP-28: el código viaja cifrado; en claro solo si no se pudo cifrar.
        var code = tokenProtector.Seal(
            AuthTokenPayloadSchemas.OnboardingOtp,
            AuthTokenPayloadSchemas.OnboardingOtpBinding(PlatformTenant.Id, challenge.Id),
            otpCode
        );
        await bus.PublishAsync(
            new OnboardingOtpRequestedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                ChallengeId = challenge.Id,
                Email = challenge.Email,
                OtpCode = code.RawToken,
                ProtectedOtpCode = code.ProtectedToken,
                ExpiresAtUtc = challenge.ExpiresAtUtc,
                CorrelationId = correlation.CorrelationId,
            }
        );
        return Result.Success();
    }
}
