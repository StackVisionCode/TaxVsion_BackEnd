using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

/// <summary>Revisión posterior de una activación de emergencia por otra persona (DV2-05), con motivo.</summary>
public sealed record ReviewBreakGlassAccountCommand(
    Guid TargetUserId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>
/// El dominio exige que el revisor no sea la propia cuenta y una sola revisión por activación. Guarda y luego
/// publica el registro del operador por el outbox.
/// </summary>
public static class ReviewBreakGlassAccountHandler
{
    public static async Task<Result> Handle(
        ReviewBreakGlassAccountCommand command,
        IUserRepository users,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var account = await users.GetByIdAsync(command.TargetUserId, ct);
        if (
            account is null
            || account.TenantId != PlatformTenant.Id
            || account.ActorType != UserActorType.PlatformAdmin
        )
            return Result.Failure(new Error("User.NotFound", "Operator does not exist."));

        var before = BreakGlassNotices.Snapshot(account);
        var reviewed = account.RecordBreakGlassReview(command.RequestedByUserId, DateTime.UtcNow);
        if (reviewed.IsFailure)
            return reviewed;

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                BreakGlassNotices.ReviewedAction,
                AuthOperatorAudit.UserResource,
                account.Id.ToString()
            )
            {
                TargetTenantId = PlatformTenant.Id,
                Reason = reason.Value.Value,
                Before = before,
                After = BreakGlassNotices.Snapshot(account),
            }
        );
        if (record.IsFailure)
            return Result.Failure(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success();
    }
}
