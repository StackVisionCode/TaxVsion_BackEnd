using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

/// <summary>Estado y calendario de retención de una oficina después de cerrarla o posponer su purga.</summary>
public sealed record PlatformTenantRetentionResponse(
    string Status,
    long Version,
    DateTime? ClosedAtUtc,
    DateTime? ExportWindowEndsAtUtc,
    DateTime? PurgeScheduledAtUtc,
    string? PurgeHoldReason
)
{
    public static PlatformTenantRetentionResponse From(Domain.Tenant tenant) =>
        new(
            tenant.Status.ToString(),
            tenant.Version,
            tenant.ClosedAtUtc,
            tenant.ExportWindowEndsAtUtc,
            tenant.PurgeScheduledAtUtc,
            tenant.PurgeHoldReason
        );
}

/// <summary>
/// V2-F5-L09: cierre desde la consola. Motivo obligatorio y la versión que leyó el operador; el agregado fija la
/// ventana de exportación (90 días) y la purga (12 meses), deja el historial y avisa con la ventana.
/// </summary>
public sealed record CloseTenantCommand(
    Guid TenantId,
    string? Reason,
    string? ReasonCode,
    string? TicketId,
    Guid ActorUserId,
    long ExpectedVersion,
    PlatformOperatorStamp? Operator = null
);

public static class CloseTenantHandler
{
    public static async Task<Result<PlatformTenantRetentionResponse>> Handle(
        CloseTenantCommand command,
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

        var before = tenant.Status.ToString();
        var closed = tenant.Close(
            command.Reason,
            command.ReasonCode,
            command.TicketId,
            command.ActorUserId,
            command.ExpectedVersion,
            clock.GetUtcNow().UtcDateTime
        );
        if (closed.IsFailure)
            return Result.Failure<PlatformTenantRetentionResponse>(closed.Error);

        var recorded = tenant.StatusChanges.Last();
        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.Closed, "Tenant", tenant.Id.ToString())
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
                    exportWindowEndsAtUtc = tenant.ExportWindowEndsAtUtc,
                    purgeScheduledAtUtc = tenant.PurgeScheduledAtUtc,
                },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformTenantRetentionResponse>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success(PlatformTenantRetentionResponse.From(tenant));
    }
}
