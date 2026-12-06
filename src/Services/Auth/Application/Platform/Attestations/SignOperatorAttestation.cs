using System.Net;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Attestations;

/// <summary>Usuario, sesión y superficie salen del token del llamador; versión, nombre y ubicación del body.</summary>
public sealed record SignOperatorAttestationCommand(
    Guid UserId,
    Guid SessionId,
    SessionSurface Surface,
    Guid VersionId,
    string? TypedFullName,
    bool? LocatedInUnitedStates,
    PlatformOperatorStamp? Operator = null
);

public sealed record SignOperatorAttestationResponse(
    Guid AttestationId,
    int NoticeVersion,
    DateTime SignedAtUtc,
    bool LocatedInUnitedStates,
    string AccessToken,
    int ExpiresInSeconds
);

/// <summary>
/// El propio operador firma la versión vigente (DV2-22). Una firma por operador y versión: repetir devuelve la que
/// ya existe. Después emite un access token de la MISMA sesión y superficie con las marcas recalculadas; el refresh no
/// cambia. La auditoría lleva versión y hash, nunca el texto ni el nombre escrito.
/// </summary>
public static class SignOperatorAttestationHandler
{
    private static readonly Error SessionEnded = new("Auth.SessionRevoked", "Session is no longer active.");

    public static async Task<Result<SignOperatorAttestationResponse>> Handle(
        SignOperatorAttestationCommand command,
        IUserRepository users,
        ISessionRepository sessions,
        ITenantRegistry tenants,
        IRoleRepository roles,
        IOperatorNoticeRepository notices,
        IOperatorAttestationRepository attestations,
        IJwtTokenGenerator jwt,
        ApplicationAccessGate applicationAccess,
        IRequestContext request,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || !user.IsActive || user.ActorType != UserActorType.PlatformAdmin)
            return Result.Failure<SignOperatorAttestationResponse>(SessionEnded);

        var session = await sessions.GetSessionByIdAsync(command.SessionId, ct);
        if (session is null || !session.IsActive || session.UserId != user.Id)
            return Result.Failure<SignOperatorAttestationResponse>(SessionEnded);

        var tenant = await tenants.GetByIdAsync(user.TenantId, ct);
        if (tenant is null || !tenant.IsActive)
            return Result.Failure<SignOperatorAttestationResponse>(new Error("Tenant.Inactive", "Tenant is inactive."));

        var current = await notices.GetCurrentAsync(ct);
        if (current is null)
            return Result.Failure<SignOperatorAttestationResponse>(OperatorNoticeErrors.NoneCurrent);
        if (current.Id != command.VersionId)
            return Result.Failure<SignOperatorAttestationResponse>(AttestationErrors.VersionNotCurrent);

        var attestation = await attestations.FindAsync(user.Id, current.Id, ct);
        if (attestation is null)
        {
            var signed = OperatorAttestation.Sign(
                user.Id,
                current,
                command.VersionId,
                command.TypedFullName,
                command.LocatedInUnitedStates,
                MaskIp(request.IpAddress),
                DateTime.UtcNow
            );
            if (signed.IsFailure)
                return Result.Failure<SignOperatorAttestationResponse>(signed.Error);
            attestation = signed.Value;

            var record = AuthOperatorAudit.Build(
                command.Operator,
                new PlatformOperatorAction(
                    OperatorAttestationAudit.Signed,
                    OperatorAttestationAudit.AttestationResource,
                    attestation.Id.ToString()
                )
                {
                    After = new
                    {
                        noticeVersionId = current.Id,
                        noticeVersion = attestation.NoticeVersion,
                        contentHash = attestation.ContentHash,
                        locatedInUnitedStates = attestation.LocatedInUnitedStates,
                    },
                }
            );
            if (record.IsFailure)
                return Result.Failure<SignOperatorAttestationResponse>(record.Error);

            await attestations.AddAsync(attestation, ct);
            await unitOfWork.SaveChangesAsync(ct);
            await AuthOperatorAudit.PublishAsync(bus, record.Value);
        }

        // Emite un token nuevo: misma puerta y mismas marcas que la renovación.
        if (await applicationAccess.CheckAsync(user, command.Surface, "attestation", ct) is { } denied)
            return Result.Failure<SignOperatorAttestationResponse>(denied);

        var (roleNames, _) = await UserAccessResolver.ResolveAsync(user, roles, ct);
        var (passwordChangeOnly, mfaEnrollmentOnly, attestationOnly) = await applicationAccess.RestrictedMarksAsync(
            user,
            command.Surface,
            ct
        );
        var accessToken = jwt.Generate(
            user,
            UserAccessResolver.EffectiveTimeZone(user, tenant),
            session.Id,
            roleNames,
            ["refresh"],
            command.Surface,
            mfaEnrollmentOnly: mfaEnrollmentOnly,
            passwordChangeOnly: passwordChangeOnly,
            operatorAttestationOnly: attestationOnly
        );

        return Result.Success(
            new SignOperatorAttestationResponse(
                attestation.Id,
                attestation.NoticeVersion,
                attestation.SignedAtUtc,
                attestation.LocatedInUnitedStates,
                accessToken.Token,
                accessToken.ExpiresInSeconds
            )
        );
    }

    private static string? MaskIp(string? ip) =>
        IPAddress.TryParse(ip, out var address) ? OperatorIpMask.Mask(address) : null;
}
