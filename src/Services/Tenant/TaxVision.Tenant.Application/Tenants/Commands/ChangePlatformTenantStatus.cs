using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

/// <summary>
/// V2-F5-L01: cambio de estado desde la consola. Motivo obligatorio, código y ticket opcionales y la versión que leyó
/// el operador (otra = 409).
/// </summary>
public sealed record ChangePlatformTenantStatusCommand(
    Guid TenantId,
    EnumTenantStatus.TenantStatus Status,
    string? Reason,
    string? ReasonCode,
    string? TicketId,
    Guid ActorUserId,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

public sealed record PlatformTenantStatusResponse(string Status, long Version);

public static class ChangePlatformTenantStatusHandler
{
    public static async Task<Result<PlatformTenantStatusResponse>> Handle(
        ChangePlatformTenantStatusCommand command,
        ITenantRepository tenants,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Solo oficinas de clientes: la de plataforma se trata como inexistente.
        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        if (tenant is null || tenant.Kind != TenantKind.Customer)
            return Result.Failure<PlatformTenantStatusResponse>(new Error("Tenant.NotFound", "Tenant does not exist."));

        var before = tenant.Status.ToString();
        var change = tenant.ChangeStatus(
            command.Status,
            command.Reason,
            command.TicketId,
            command.ActorUserId,
            command.ExpectedVersion,
            clock.GetUtcNow().UtcDateTime,
            command.ReasonCode
        );
        if (change.IsFailure)
            return Result.Failure<PlatformTenantStatusResponse>(change.Error);

        var recorded = tenant.StatusChanges.Last();
        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.StatusChanged, "Tenant", tenant.Id.ToString())
            {
                TargetTenantId = tenant.Id,
                Reason = recorded.Reason,
                TicketId = recorded.TicketId,
                Before = new { status = before },
                After = new
                {
                    status = tenant.Status.ToString(),
                    reasonCode = recorded.ReasonCode,
                    version = tenant.Version,
                },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformTenantStatusResponse>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success(new PlatformTenantStatusResponse(tenant.Status.ToString(), tenant.Version));
    }
}
