using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Commands;

/// <summary>PlatformAdmin: vuelve a anunciar el estado actual de una oficina para reparar las
/// proyecciones (Auth, PaymentApp, PaymentClient). Idempotente: los consumidores fijan el valor.</summary>
public sealed record RepublishTenantStatusCommand(Guid TenantId, PlatformOperatorStamp? Operator = null);

/// <summary>TEN-4: reposición de todas las oficinas, una por mensaje. Devuelve cuántas encoló.</summary>
public sealed record RepublishAllTenantStatusCommand(PlatformOperatorStamp? Operator = null);

public static class RepublishAllTenantStatusHandler
{
    private const int PageSize = 200;

    public static async Task<int> Handle(
        RepublishAllTenantStatusCommand command,
        ITenantReadService tenants,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var total = 0;
        for (var page = 1; ; page++)
        {
            var batch = await tenants.GetPageAsync(page, PageSize, ct);
            foreach (var tenant in batch)
                await bus.PublishAsync(new RepublishTenantStatusCommand(tenant.Id));

            total += batch.Count;
            if (batch.Count < PageSize)
                break;
        }

        // Los mensajes por oficina van sin sello: una sola entrada con el conteo.
        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.AllStatusRepublished, "Tenant", "all")
            {
                After = new { enqueued = total },
            }
        );
        if (audit.IsSuccess)
            await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return total;
    }
}

public static class RepublishTenantStatusHandler
{
    public static async Task<Result> Handle(
        RepublishTenantStatusCommand command,
        ITenantRepository tenants,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(command.TenantId, ct);
        if (tenant is null)
            return Result.Failure(new Error("Tenant.NotFound", "Tenant does not exist."));

        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.StatusRepublished, "Tenant", tenant.Id.ToString())
            {
                TargetTenantId = tenant.Id,
            }
        );
        if (audit.IsFailure)
            return audit;

        await bus.PublishAsync(TenantStatusEvents.From(tenant, correlation.CorrelationId));
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
