using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

public sealed record ChangeTenantStatusCommand(
    Guid TenantId,
    EnumTenantStatus.TenantStatus Status,
    PlatformOperatorStamp? Operator = null
)
{
    /// <summary>Motivo opcional del PATCH viejo (hasta V2-F9-L03); si viene, de 10 a 500 caracteres.</summary>
    public string? Reason { get; init; }

    /// <summary>Quién lo pidió, para el historial.</summary>
    public Guid? ActorUserId { get; init; }
}

public static class ChangeTenantStatusHandler
{
    public static async Task<Result> Handle(
        ChangeTenantStatusCommand command,
        ITenantRepository tenants,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        if (tenant is null)
            return Result.Failure(new Error("Tenant.NotFound", "Tenant does not exist."));

        var before = tenant.Status.ToString();
        var change = tenant.ChangeStatus(
            command.Status,
            command.Reason,
            command.ActorUserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (change.IsFailure)
            return change;

        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.StatusChanged, "Tenant", tenant.Id.ToString())
            {
                TargetTenantId = tenant.Id,
                Reason = command.Reason,
                Before = new { status = before },
                After = new { status = tenant.Status.ToString() },
            }
        );
        if (audit.IsFailure)
            return audit;

        await unitOfWork.SaveChangesAsync(ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success();
    }
}
