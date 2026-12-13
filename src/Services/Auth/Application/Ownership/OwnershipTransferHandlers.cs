using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Ownership;

/// <summary>Lo que ve un administrador de la oficina sobre el dueño y sus cambios en curso.</summary>
internal static class OwnershipState
{
    public static async Task<OwnershipStateResponse> BuildAsync(
        Guid tenantId,
        Guid userId,
        IOwnershipRepository ownership,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var policy = await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(now);
        var owner = await ownership.GetOwnerAsync(tenantId, ct);
        var transfer = await ownership.GetOpenTransferAsync(tenantId, now, ct);
        var isOwner = owner?.Id == userId;
        // El cambio por soporte solo lo ve el dueño actual, que es quien puede rechazarlo.
        var support = isOwner ? await ownership.GetPendingOwnerChangeAsync(tenantId, ct) : null;

        var ids = new List<Guid>();
        if (transfer is not null)
            ids.AddRange([transfer.FromUserId, transfer.ToUserId]);
        if (support?.NewOwnerUserId is { } newOwnerId)
            ids.Add(newOwnerId);
        var names = await ownership.GetUsersAsync(ids, ct);

        return new OwnershipStateResponse(
            owner?.Id,
            isOwner,
            transfer is null
                ? null
                : new OwnershipTransferView(
                    transfer.Id,
                    transfer.FromUserId,
                    NameOf(names, transfer.FromUserId),
                    transfer.ToUserId,
                    NameOf(names, transfer.ToUserId),
                    transfer.Status,
                    transfer.CreatedAtUtc,
                    transfer.ExpiresAtUtc,
                    transfer.AcceptedAtUtc,
                    transfer.RevertibleUntilUtc
                ),
            support is null
                ? null
                : new SupportOwnerChangeView(
                    support.Id,
                    support.TicketNumber,
                    support.NewOwnerUserId!.Value,
                    NameOf(names, support.NewOwnerUserId.Value),
                    support.RequestedAtUtc,
                    support.EligibleAtUtc
                ),
            policy.TransferAcceptDays,
            policy.TransferRevertDays
        );
    }

    public static string NameOf(IReadOnlyDictionary<Guid, User> users, Guid id) =>
        users.TryGetValue(id, out var user) ? $"{user.Name} {user.LastName}".Trim() : string.Empty;

    /// <summary>Usuario de la oficina del token; null si no existe o es de otra oficina.</summary>
    public static async Task<User?> OfficeUserAsync(
        IUserRepository users,
        Guid tenantId,
        Guid userId,
        CancellationToken ct
    ) => await users.GetByIdAsync(userId, ct) is { } user && user.TenantId == tenantId ? user : null;

    public static Result<OwnershipStateResponse> Fail(Error error) => Result.Failure<OwnershipStateResponse>(error);
}

public static class GetOwnershipStateHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        GetOwnershipStateQuery query,
        IOwnershipRepository ownership,
        CancellationToken ct
    ) => Result.Success(await OwnershipState.BuildAsync(query.TenantId, query.UserId, ownership, ct));
}

/// <summary>
/// Solo el dueño la inicia, hacia otro administrador activo de su oficina. Una sola abierta a la vez y nunca con un
/// cambio de dueño por soporte pendiente. Avisa al administrador que la recibe.
/// </summary>
public static class StartOwnershipTransferHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        StartOwnershipTransferCommand command,
        IUserRepository users,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var owner = await OwnershipState.OfficeUserAsync(users, command.TenantId, command.UserId, ct);
        if (owner is null)
            return OwnershipState.Fail(OwnershipErrors.NotOwner);
        var target = await OwnershipState.OfficeUserAsync(users, command.TenantId, command.ToUserId, ct);
        if (target is null)
            return OwnershipState.Fail(OwnershipErrors.TargetNotAdmin);

        var policy = await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(now);
        var started = OwnershipTransfer.Start(owner, target, now, policy.TransferAcceptWindow);
        if (started.IsFailure)
            return OwnershipState.Fail(started.Error);

        if (
            await ownership.GetOpenTransferAsync(command.TenantId, now, ct) is not null
            || await ownership.GetPendingOwnerChangeAsync(command.TenantId, ct) is not null
        )
            return OwnershipState.Fail(OwnershipErrors.AlreadyOpen);

        // Una pendiente ya caducada que el job todavía no cerró ocupa el índice único: se cierra aquí.
        var stale = await ownership.GetPendingTransferAsync(command.TenantId, ct);
        if (stale is not null && stale.Expire(now).IsSuccess)
            await OwnershipAudit.RecordAsync(
                audit,
                request,
                correlation.CorrelationId,
                stale,
                null,
                OwnershipAudit.TransferExpired,
                ct
            );

        var transfer = started.Value;
        await ownership.AddTransferAsync(transfer, ct);
        await OwnershipAudit.RecordAsync(
            audit,
            request,
            correlation.CorrelationId,
            transfer,
            owner.Id,
            OwnershipAudit.TransferStarted,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await OwnershipAudit.AlertAsync(
            bus,
            command.TenantId,
            target.Id,
            SecurityAlertType.OwnershipTransferRequested,
            owner.Id,
            request,
            correlation
        );
        return Result.Success(await OwnershipState.BuildAsync(command.TenantId, command.UserId, ownership, ct));
    }
}

/// <summary>
/// La acepta el administrador invitado, con MFA (la reautenticación la exige el endpoint). El dueño anterior queda
/// como administrador y recibe el aviso por correo y en la app.
/// </summary>
public static class AcceptOwnershipTransferHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        AcceptOwnershipTransferCommand command,
        IUserRepository users,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var transfer = await ownership.GetTransferAsync(command.TenantId, command.TransferId, ct);
        if (transfer is null)
            return OwnershipState.Fail(OwnershipErrors.NotFound);
        var acceptor = await OwnershipState.OfficeUserAsync(users, command.TenantId, command.UserId, ct);
        if (acceptor is null)
            return OwnershipState.Fail(OwnershipErrors.NotRecipient);

        var policy = await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(now);
        var accepted = transfer.Accept(acceptor, now, policy.TransferRevertWindow);
        if (accepted.IsFailure)
            return OwnershipState.Fail(accepted.Error);

        var previousOwner = await OwnershipState.OfficeUserAsync(users, command.TenantId, transfer.FromUserId, ct);
        if (previousOwner is null)
            return OwnershipState.Fail(OwnershipErrors.OwnerChanged);
        var handed = User.HandOverOwnership(previousOwner, acceptor, acceptor.Id, "Ownership transfer accepted");
        if (handed.IsFailure)
            return OwnershipState.Fail(OwnershipErrors.OwnerChanged);

        await OwnershipAudit.RecordAsync(
            audit,
            request,
            correlation.CorrelationId,
            transfer,
            acceptor.Id,
            OwnershipAudit.TransferAccepted,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await OwnershipAudit.AlertAsync(
            bus,
            command.TenantId,
            previousOwner.Id,
            SecurityAlertType.OwnershipTransferred,
            acceptor.Id,
            request,
            correlation
        );
        return Result.Success(await OwnershipState.BuildAsync(command.TenantId, command.UserId, ownership, ct));
    }
}

public static class DeclineOwnershipTransferHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        DeclineOwnershipTransferCommand command,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    ) =>
        await OwnershipClose.RunAsync(
            command.TenantId,
            command.UserId,
            command.TransferId,
            (transfer, now) => transfer.Decline(command.UserId, now),
            OwnershipAudit.TransferDeclined,
            ownership,
            audit,
            request,
            correlation,
            unitOfWork,
            ct
        );
}

public static class CancelOwnershipTransferHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        CancelOwnershipTransferCommand command,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    ) =>
        await OwnershipClose.RunAsync(
            command.TenantId,
            command.UserId,
            command.TransferId,
            (transfer, now) => transfer.Cancel(command.UserId, now),
            OwnershipAudit.TransferCancelled,
            ownership,
            audit,
            request,
            correlation,
            unitOfWork,
            ct
        );
}

/// <summary>Rechazar o cancelar una pendiente: solo cambia su estado y deja la auditoría.</summary>
internal static class OwnershipClose
{
    public static async Task<Result<OwnershipStateResponse>> RunAsync(
        Guid tenantId,
        Guid userId,
        Guid transferId,
        Func<OwnershipTransfer, DateTime, Result> close,
        string action,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var transfer = await ownership.GetTransferAsync(tenantId, transferId, ct);
        if (transfer is null)
            return OwnershipState.Fail(OwnershipErrors.NotFound);
        var closed = close(transfer, DateTime.UtcNow);
        if (closed.IsFailure)
            return OwnershipState.Fail(closed.Error);

        await OwnershipAudit.RecordAsync(audit, request, correlation.CorrelationId, transfer, userId, action, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(await OwnershipState.BuildAsync(tenantId, userId, ownership, ct));
    }
}

/// <summary>El dueño anterior la deshace dentro del plazo; quien la había aceptado vuelve a administrador.</summary>
public static class RevertOwnershipTransferHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        RevertOwnershipTransferCommand command,
        IUserRepository users,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var transfer = await ownership.GetTransferAsync(command.TenantId, command.TransferId, ct);
        if (transfer is null)
            return OwnershipState.Fail(OwnershipErrors.NotFound);
        var reverted = transfer.Revert(command.UserId, DateTime.UtcNow);
        if (reverted.IsFailure)
            return OwnershipState.Fail(reverted.Error);

        var previousOwner = await OwnershipState.OfficeUserAsync(users, command.TenantId, transfer.FromUserId, ct);
        var currentOwner = await OwnershipState.OfficeUserAsync(users, command.TenantId, transfer.ToUserId, ct);
        if (previousOwner is null || currentOwner is null)
            return OwnershipState.Fail(OwnershipErrors.OwnerChanged);
        var handed = User.HandOverOwnership(
            currentOwner,
            previousOwner,
            previousOwner.Id,
            "Ownership transfer reverted"
        );
        if (handed.IsFailure)
            return OwnershipState.Fail(OwnershipErrors.OwnerChanged);

        await OwnershipAudit.RecordAsync(
            audit,
            request,
            correlation.CorrelationId,
            transfer,
            previousOwner.Id,
            OwnershipAudit.TransferReverted,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await OwnershipAudit.AlertAsync(
            bus,
            command.TenantId,
            currentOwner.Id,
            SecurityAlertType.OwnershipTransferReverted,
            previousOwner.Id,
            request,
            correlation
        );
        return Result.Success(await OwnershipState.BuildAsync(command.TenantId, command.UserId, ownership, ct));
    }
}

/// <summary>El dueño actual se opone a un cambio de dueño registrado por soporte: ya no se aplica.</summary>
public static class RejectSupportOwnerChangeHandler
{
    public static async Task<Result<OwnershipStateResponse>> Handle(
        RejectSupportOwnerChangeCommand command,
        IUserRepository users,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var supportRequest = await ownership.GetRequestAsync(command.RequestId, ct);
        if (supportRequest is null || supportRequest.TargetTenantId != command.TenantId)
            return OwnershipState.Fail(IdentitySupportErrors.NotFound);
        var owner = await OwnershipState.OfficeUserAsync(users, command.TenantId, command.UserId, ct);
        if (owner is null || !owner.IsOwner)
            return OwnershipState.Fail(IdentitySupportErrors.NotCurrentOwner);
        var rejected = supportRequest.RejectByOwner(owner.Id, DateTime.UtcNow);
        if (rejected.IsFailure)
            return OwnershipState.Fail(rejected.Error);

        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            owner.Id,
            IdentitySupportAudit.OfficeOwnerChangeRejected,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(await OwnershipState.BuildAsync(command.TenantId, command.UserId, ownership, ct));
    }
}

/// <summary>
/// Paso del job: vence una transferencia pendiente que nadie aceptó, una por unidad. Devuelve <c>false</c> si no había
/// nada que hacer.
/// </summary>
public static class OwnershipTransferSweep
{
    public const int BatchSize = 100;

    public static async Task<bool> ExpireAsync(
        Guid transferId,
        DateTime nowUtc,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IUnitOfWork unitOfWork,
        string correlationId,
        CancellationToken ct
    )
    {
        var transfer = await ownership.GetTransferByIdAsync(transferId, ct);
        if (transfer is null || transfer.Expire(nowUtc).IsFailure)
            return false;

        await OwnershipAudit.RecordAsync(
            audit,
            null,
            correlationId,
            transfer,
            null,
            OwnershipAudit.TransferExpired,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        return true;
    }
}
