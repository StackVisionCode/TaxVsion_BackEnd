using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.OfficeExports;

/// <summary>Estado del pedido de la oficina para su pantalla de bloqueo o de cierre.</summary>
public static class GetOfficeExportAccessHandler
{
    public static async Task<OfficeExportAccessResponse> Handle(
        GetOfficeExportAccessQuery query,
        IOfficeExportRepository exports,
        CancellationToken ct
    )
    {
        var latest = await exports.GetLatestAsync(query.TenantId, ct);
        // Un pedido retirado es de un bloqueo anterior: empieza de cero.
        if (latest is null || latest.Status == OfficeExportRequestStatus.Withdrawn)
            return OfficeExportAccessResponse.Empty;
        var requesters = await exports.GetUsersAsync([latest.RequestedByUserId], ct);
        return OfficeExportAccess.Of(latest, requesters.GetValueOrDefault(latest.RequestedByUserId), DateTime.UtcNow);
    }
}

internal static class OfficeExportAccess
{
    public static OfficeExportAccessResponse Of(OfficeExportRequest request, User? requester, DateTime nowUtc) =>
        new(
            StateOf(request, nowUtc),
            request.TicketNumber,
            request.RequestedAtUtc,
            requester is null ? null : OfficeExportWrites.NameOf(requester),
            request.ResolvedAtUtc,
            request.ReleasedUntilUtc,
            request.DeclineReason
        );

    private static OfficeExportAccessState StateOf(OfficeExportRequest request, DateTime nowUtc) =>
        request.Status switch
        {
            OfficeExportRequestStatus.Pending => OfficeExportAccessState.Pending,
            OfficeExportRequestStatus.Released when request.IsReleaseInForce(nowUtc) =>
                OfficeExportAccessState.Released,
            OfficeExportRequestStatus.Released => OfficeExportAccessState.Expired,
            OfficeExportRequestStatus.Declined => OfficeExportAccessState.Declined,
            _ => OfficeExportAccessState.None,
        };
}

/// <summary>
/// El administrador de una oficina bloqueada o cerrada pide sus datos. Uno pendiente por oficina; mientras espera, el
/// plazo de cierre queda congelado.
/// </summary>
public static class SendOfficeExportRequestHandler
{
    public static async Task<Result<OfficeExportAccessResponse>> Handle(
        SendOfficeExportRequestCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IOfficeExportRepository exports,
        ClosedTenantExportWindow exportWindow,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is not { IsActive: true, ActorType: UserActorType.TenantAdmin } || !exportWindow.Enabled)
            return Result.Failure<OfficeExportAccessResponse>(OfficeExportErrors.NotAvailable);
        var office = await tenants.GetByIdAsync(user.TenantId, ct);
        if (office is null || OfficeExportWrites.StateOf(office, now) is not { } state)
            return Result.Failure<OfficeExportAccessResponse>(OfficeExportErrors.NotAvailable);
        if (await exports.GetPendingAsync(office.Id, ct) is not null)
            return Result.Failure<OfficeExportAccessResponse>(OfficeExportErrors.AlreadyPending);
        if (office.IsExportReleased(now))
            return Result.Failure<OfficeExportAccessResponse>(OfficeExportErrors.AlreadyReleased);

        var sent = OfficeExportRequest.Send(office.Id, user.Id, state, command.Purpose, command.Note, now);
        if (sent.IsFailure)
            return Result.Failure<OfficeExportAccessResponse>(sent.Error);

        await exports.AddAsync(sent.Value, ct);
        office.MarkExportRequested(now);
        await OfficeExportWrites.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            sent.Value,
            user.Id,
            OfficeExportAudit.OfficeRequested,
            ct
        );
        // El número del pedido lo asigna la base: se guarda antes de avisar.
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(OfficeExportWrites.StateChanged(sent.Value, correlation.CorrelationId));
        await bus.PublishAsync(
            OfficeExportWrites.Requested(
                sent.Value,
                office,
                OfficeExportWrites.NameOf(user),
                isReminder: false,
                correlation.CorrelationId
            )
        );
        return Result.Success(OfficeExportAccess.Of(sent.Value, user, now));
    }
}
