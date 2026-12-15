using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.OfficeExports;
using Wolverine;

namespace TaxVision.Auth.Application.OfficeExports;

public static class ListOfficeExportRequestsHandler
{
    public const int MaxRows = 200;

    public static async Task<IReadOnlyList<OfficeExportRequestView>> Handle(
        ListOfficeExportRequestsQuery query,
        IOfficeExportRepository exports,
        ITenantRegistry tenants,
        CancellationToken ct
    ) =>
        await OfficeExportWrites.ViewsAsync(
            await exports.ListAsync(query.Status, query.OfficeTenantId, MaxRows, ct),
            exports,
            tenants,
            DateTime.UtcNow,
            ct
        );
}

/// <summary>Respuesta común: cambia el pedido y la oficina juntos; el handler guarda y después avisa.</summary>
internal static class OfficeExportDecision
{
    public static async Task<Result<OfficeExportRequestView>> ApplyAsync(
        Guid operatorUserId,
        Guid requestId,
        PlatformOperatorStamp? stamp,
        Func<OfficeExportRequest, OfficeExportPolicy, DateTime, Result> decide,
        string platformAction,
        string officeAction,
        IUserRepository users,
        ITenantRegistry tenants,
        IOfficeExportRepository exports,
        IPlatformSettings platform,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        if (await IdentitySupportWrites.OperatorAsync(users, operatorUserId, ct) is null)
            return Result.Failure<OfficeExportRequestView>(OfficeExportErrors.OperatorNotAllowed);
        var exportRequest = await exports.GetAsync(requestId, ct);
        var office = exportRequest is null ? null : await tenants.GetByIdAsync(exportRequest.OfficeTenantId, ct);
        if (exportRequest is null || office is null)
            return Result.Failure<OfficeExportRequestView>(OfficeExportErrors.NotFound);

        var policy = await exports.GetPolicyAsync(ct) ?? OfficeExportPolicy.CreateDefault(now);
        var before = OfficeExportWrites.Snapshot(exportRequest);
        var decided = decide(exportRequest, policy, now);
        if (decided.IsFailure)
            return Result.Failure<OfficeExportRequestView>(decided.Error);
        var record = OfficeExportWrites.Audit(stamp, platformAction, exportRequest, before);
        if (record.IsFailure)
            return Result.Failure<OfficeExportRequestView>(record.Error);

        office.ResolveExportRequest(exportRequest.ReleasedUntilUtc, OfficeExportWrites.ClosedSince(office), now);
        await OfficeExportWrites.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            exportRequest,
            operatorUserId,
            officeAction,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await bus.PublishAsync(OfficeExportWrites.StateChanged(exportRequest, correlation.CorrelationId));
        // Si su cuenta ya no está, no hay a quién escribirle.
        if (await users.GetByIdAsync(exportRequest.RequestedByUserId, ct) is { IsActive: true } requester)
            await bus.PublishAsync(
                OfficeExportWrites.Decided(exportRequest, office, requester, platform, correlation.CorrelationId)
            );
        return Result.Success((await OfficeExportWrites.ViewsAsync([exportRequest], exports, tenants, now, ct))[0]);
    }
}

/// <summary>Libera todas las descargas por los días de la política.</summary>
public static class ReleaseOfficeExportHandler
{
    public static Task<Result<OfficeExportRequestView>> Handle(
        ReleaseOfficeExportCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IOfficeExportRepository exports,
        IPlatformSettings platform,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        OfficeExportDecision.ApplyAsync(
            command.OperatorUserId,
            command.RequestId,
            command.Operator,
            (exportRequest, policy, now) =>
                exportRequest.Release(command.OperatorUserId, now.AddDays(policy.ReleaseDays), command.Note, now),
            OfficeExportAudit.Released,
            OfficeExportAudit.OfficeReleased,
            users,
            tenants,
            exports,
            platform,
            audit,
            request,
            correlation,
            unitOfWork,
            bus,
            ct
        );
}

/// <summary>No libera, solo por uno de los motivos fijos. La oficina puede pedir otra vez.</summary>
public static class DeclineOfficeExportHandler
{
    public static Task<Result<OfficeExportRequestView>> Handle(
        DeclineOfficeExportCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IOfficeExportRepository exports,
        IPlatformSettings platform,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        OfficeExportDecision.ApplyAsync(
            command.OperatorUserId,
            command.RequestId,
            command.Operator,
            (exportRequest, _, now) => exportRequest.Decline(command.OperatorUserId, command.Reason, command.Note, now),
            OfficeExportAudit.Declined,
            OfficeExportAudit.OfficeDeclined,
            users,
            tenants,
            exports,
            platform,
            audit,
            request,
            correlation,
            unitOfWork,
            bus,
            ct
        );
}

public static class GetOfficeExportPolicyHandler
{
    public static async Task<OfficeExportPolicyView> Handle(
        GetOfficeExportPolicyQuery query,
        IOfficeExportRepository exports,
        CancellationToken ct
    ) =>
        OfficeExportPolicyView.From(
            await exports.GetPolicyAsync(ct) ?? OfficeExportPolicy.CreateDefault(DateTime.UtcNow)
        );
}

public static class UpdateOfficeExportPolicyHandler
{
    public static async Task<Result<OfficeExportPolicyView>> Handle(
        UpdateOfficeExportPolicyCommand command,
        IOfficeExportRepository exports,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var policy = await exports.GetPolicyAsync(ct);
        var isNew = policy is null;
        policy ??= OfficeExportPolicy.CreateDefault(now);
        var before = OfficeExportPolicyView.From(policy);

        var changed = policy.Change(
            command.ReleaseDays,
            command.ReminderDays,
            command.Reason,
            command.ActorUserId,
            now
        );
        if (changed.IsFailure)
            return Result.Failure<OfficeExportPolicyView>(changed.Error);

        var after = OfficeExportPolicyView.From(policy);
        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                OfficeExportAudit.PolicyUpdated,
                nameof(OfficeExportPolicy),
                OfficeExportPolicy.GlobalId
            )
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = before with { UpdatedAtUtc = null },
                After = after with { UpdatedAtUtc = null },
            }
        );
        if (record.IsFailure)
            return Result.Failure<OfficeExportPolicyView>(record.Error);

        if (isNew)
            await exports.AddPolicyAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(after);
    }
}
