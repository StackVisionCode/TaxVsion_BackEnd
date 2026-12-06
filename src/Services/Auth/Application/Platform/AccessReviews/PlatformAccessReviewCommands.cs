using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.AccessReviews;

public sealed record RecordPlatformAccessReviewCommand(
    Guid RequestedByUserId,
    IReadOnlyList<AccessReviewDecisionInput>? Decisions,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record PlatformAccessReviewRecordedResponse(Guid Id, DateTime ReviewedAtUtc);

/// <summary>Acciones de la revisión de accesos en la auditoría de plataforma. Las notas no viajan.</summary>
public static class PlatformAccessReviewAudit
{
    public const string Resource = "PlatformAccessReview";
    public const string Recorded = "access_review.recorded";

    public static object Snapshot(PlatformAccessReview review) =>
        new
        {
            reviewedAtUtc = review.ReviewedAtUtc,
            operatorCount = review.Decisions.Count,
            keepCount = review.KeepCount,
            revokeCount = review.RevokeCount,
            revokedUserIds = review
                .Decisions.Where(decision => decision.Decision == AccessReviewDecision.Revoke)
                .Select(decision => decision.UserId)
                .ToList(),
        };
}

/// <summary>
/// Registra la revisión trimestral: el revisor debe ser un operador activo con el permiso por sus roles y la revisión
/// cubre a todos los operadores activos de ese momento. Retirar no desactiva: la baja es otra acción con su motivo.
/// </summary>
public static class RecordPlatformAccessReviewHandler
{
    public static async Task<Result<PlatformAccessReviewRecordedResponse>> Handle(
        RecordPlatformAccessReviewCommand command,
        IUserRepository users,
        IRoleRepository roles,
        IPlatformAccessReviewRepository reviews,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reviewer = await users.GetByIdAsync(command.RequestedByUserId, ct);
        var mayReview = await MayReviewAsync(reviewer, roles, ct);
        var active = await reviews.GetActiveOperatorIdsAsync(ct);

        var recorded = PlatformAccessReview.Record(
            command.RequestedByUserId,
            mayReview,
            active,
            command.Decisions,
            command.Reason,
            DateTime.UtcNow
        );
        if (recorded.IsFailure)
            return Result.Failure<PlatformAccessReviewRecordedResponse>(recorded.Error);
        var review = recorded.Value;

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                PlatformAccessReviewAudit.Recorded,
                PlatformAccessReviewAudit.Resource,
                review.Id.ToString()
            )
            {
                TargetTenantId = PlatformTenant.Id,
                Reason = review.Reason,
                After = PlatformAccessReviewAudit.Snapshot(review),
            }
        );
        if (record.IsFailure)
            return Result.Failure<PlatformAccessReviewRecordedResponse>(record.Error);

        await reviews.AddAsync(review, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(new PlatformAccessReviewRecordedResponse(review.Id, review.ReviewedAtUtc));
    }

    // Por sus roles, no por el bypass de plataforma.
    private static async Task<bool> MayReviewAsync(User? user, IRoleRepository roles, CancellationToken ct)
    {
        if (
            user is not { IsActive: true, ActorType: UserActorType.PlatformAdmin }
            || user.TenantId != PlatformTenant.Id
        )
            return false;
        var (_, permissions) = await UserAccessResolver.ResolveAsync(user, roles, ct);
        return permissions.Contains(PlatformPermissions.SecurityAccessReviewManage, StringComparer.OrdinalIgnoreCase);
    }
}
