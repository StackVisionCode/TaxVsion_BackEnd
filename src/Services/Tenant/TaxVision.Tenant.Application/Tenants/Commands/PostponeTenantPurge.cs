using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

/// <summary>
/// V2-F5-L09: pospone la purga de una oficina cerrada por retención legal. Motivo obligatorio; la ventana de
/// exportación no cambia.
/// </summary>
public sealed record PostponeTenantPurgeCommand(
    Guid TenantId,
    DateTime PurgeScheduledAtUtc,
    string? Reason,
    Guid ActorUserId,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

public static class PostponeTenantPurgeHandler
{
    public static async Task<Result<PlatformTenantRetentionResponse>> Handle(
        PostponeTenantPurgeCommand command,
        ITenantRepository tenants,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        if (tenant is null || tenant.Kind != TenantKind.Customer)
            return Result.Failure<PlatformTenantRetentionResponse>(
                new Error("Tenant.NotFound", "Tenant does not exist.")
            );

        var before = tenant.PurgeScheduledAtUtc;
        var postponed = tenant.PostponePurge(
            command.PurgeScheduledAtUtc,
            command.Reason,
            command.ActorUserId,
            command.ExpectedVersion,
            clock.GetUtcNow().UtcDateTime
        );
        if (postponed.IsFailure)
            return Result.Failure<PlatformTenantRetentionResponse>(postponed.Error);

        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.PurgePostponed, "Tenant", tenant.Id.ToString())
            {
                TargetTenantId = tenant.Id,
                Reason = tenant.PurgeHoldReason,
                Before = new { purgeScheduledAtUtc = before },
                After = new { purgeScheduledAtUtc = tenant.PurgeScheduledAtUtc, version = tenant.Version },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformTenantRetentionResponse>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success(PlatformTenantRetentionResponse.From(tenant));
    }
}
