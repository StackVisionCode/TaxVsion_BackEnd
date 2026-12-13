using System.Text.Json;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Terms.Personal;

/// <summary>F0-18: ¿le falta a esta persona aceptar su texto? Todo nulo si no hay nada que pedirle.</summary>
public sealed record GetMyTermsStatusQuery(Guid TenantId, Guid UserId, UserActorType ActorType);

public sealed record MyTermsStatusResponse(
    bool Accepted,
    TermsKind? Kind,
    Guid? TermsVersionId,
    string? CurrentVersion,
    string? AcceptedVersion,
    DateTime? AcceptedAtUtc
)
{
    public static readonly MyTermsStatusResponse NothingToAccept = new(true, null, null, null, null, null);
}

public static class GetMyTermsStatusHandler
{
    public static async Task<MyTermsStatusResponse> Handle(
        GetMyTermsStatusQuery query,
        PersonalTermsReader reader,
        CancellationToken ct
    )
    {
        var state = await reader.GetAsync(query.TenantId, query.UserId, query.ActorType, ct);
        return state is null
            ? MyTermsStatusResponse.NothingToAccept
            : new MyTermsStatusResponse(
                state.Accepted,
                state.Current.Kind,
                state.Current.Id,
                state.Current.Version,
                state.Latest?.TermsVersion,
                state.Latest?.AcceptedAtUtc
            );
    }
}

/// <summary><paramref name="TermsVersionId"/> es la versión que se le mostró: si ya no es la vigente, se rechaza.</summary>
public sealed record AcceptMyTermsCommand(
    Guid TenantId,
    Guid UserId,
    UserActorType ActorType,
    Guid SessionId,
    Guid TermsVersionId
);

public static class AcceptMyTermsHandler
{
    public static async Task<Result<TermsAcceptanceReceipt>> Handle(
        AcceptMyTermsCommand command,
        IUserTermsAcceptanceRepository acceptances,
        ITermsVersionRepository versions,
        AuthAuditTrail audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (PersonalTerms.KindFor(command.ActorType) is not { } kind)
            return Result.Failure<TermsAcceptanceReceipt>(PersonalTerms.NotYours);

        var now = DateTime.UtcNow;
        var current = await versions.GetCurrentAsync(kind, PersonalTerms.Locale, now, ct);
        if (current is null || current.Id != command.TermsVersionId)
            return Result.Failure<TermsAcceptanceReceipt>(PersonalTerms.VersionChanged);

        var existing = await acceptances.GetByVersionAsync(command.TenantId, command.UserId, current.Id, ct);
        if (existing is not null)
            return Result.Success(new TermsAcceptanceReceipt(existing.TermsVersion, existing.AcceptedAtUtc));

        var accepted = UserTermsAcceptance.Accept(
            command.TenantId,
            command.UserId,
            command.ActorType,
            current,
            new UserTermsEvidence(
                audit.IpAddress,
                audit.UserAgent,
                DeviceDescription.From(audit.UserAgent),
                command.SessionId
            ),
            now
        );
        if (accepted.IsFailure)
            return Result.Failure<TermsAcceptanceReceipt>(accepted.Error);

        await acceptances.AddAsync(accepted.Value, ct);
        await audit.RecordAsync(
            command.TenantId,
            command.UserId,
            AuthAuditAction.UserTermsAccepted,
            true,
            ct,
            nameof(UserTermsAcceptance),
            accepted.Value.Id,
            JsonSerializer.Serialize(
                new
                {
                    kind = kind.ToString(),
                    version = current.Version,
                    contentHash = current.ContentHash,
                    device = accepted.Value.DeviceName,
                    sessionId = command.SessionId,
                }
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new TermsAcceptanceReceipt(current.Version, now));
    }
}

public sealed record TermsAcceptanceReceipt(string TermsVersion, DateTime AcceptedAtUtc);
