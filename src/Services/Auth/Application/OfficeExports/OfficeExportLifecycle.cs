using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Tenants;
using Wolverine;

namespace TaxVision.Auth.Application.OfficeExports;

/// <summary>
/// La oficina volvió a estar activa: el pedido pendiente se retira y la liberación termina (ya exporta desde sus
/// pantallas). No guarda ni publica: el consumer guarda primero y publica después.
/// </summary>
public sealed class OfficeExportWithdrawal(IOfficeExportRepository exports, IAuthAuditWriter audit)
{
    public async Task<OfficeExportStateChangedIntegrationEvent?> ApplyAsync(
        Tenant office,
        string correlationId,
        CancellationToken ct
    )
    {
        if (office.ExportRequestPendingSinceUtc is null && office.ExportReleasedUntilUtc is null)
            return null;

        var now = DateTime.UtcNow;
        var pending = office.ExportRequestPendingSinceUtc is null ? null : await exports.GetPendingAsync(office.Id, ct);
        office.ResolveExportRequest(null, OfficeExportWrites.ClosedSince(office), now);
        if (pending is null || !pending.Withdraw(now))
            return null;

        await OfficeExportWrites.RecordOfficeAsync(
            audit,
            null,
            correlationId,
            pending,
            null,
            OfficeExportAudit.OfficeWithdrawn,
            ct
        );
        return OfficeExportWrites.StateChanged(pending, correlationId);
    }
}

/// <summary>
/// Pedidos sin respuesta: vuelve a avisar a los operadores cada tantos días. Nunca libera solo; el plazo de la oficina
/// sigue congelado mientras esperan.
/// </summary>
public static class OfficeExportReminderSweep
{
    public static async Task<bool> RemindAsync(
        Guid requestId,
        DateTime nowUtc,
        IOfficeExportRepository exports,
        ITenantRegistry tenants,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        var request = await exports.GetAsync(requestId, ct);
        var policy = await exports.GetPolicyAsync(ct) ?? OfficeExportPolicy.CreateDefault(nowUtc);
        if (request is null || !request.RemindOperators(TimeSpan.FromDays(policy.ReminderDays), nowUtc))
            return false;
        var office = await tenants.GetByIdAsync(request.OfficeTenantId, ct);
        if (office is null)
            return false;

        var requesters = await exports.GetUsersAsync([request.RequestedByUserId], ct);
        var requester = requesters.GetValueOrDefault(request.RequestedByUserId);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            OfficeExportWrites.Requested(
                request,
                office,
                requester is null ? string.Empty : OfficeExportWrites.NameOf(requester),
                isReminder: true,
                correlationId
            )
        );
        return true;
    }
}
