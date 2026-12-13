using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Application.Platform.Security;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.SecurityAlerts;

/// <summary>Alerta para la consola: IP enmascarada.</summary>
public sealed record PlatformSecurityAlertResponse(
    Guid Id,
    string Kind,
    Guid? SubjectTenantId,
    Guid? SubjectUserId,
    string? MaskedIp,
    int Count,
    int WindowMinutes,
    string? Detail,
    DateTime DetectedAtUtc
);

public sealed record SecurityAlertPolicyView(
    int FailedLoginsPerAccount,
    int FailedLoginsPerIp,
    int FailedLoginWindowMinutes,
    int AccessDeniedPerUser,
    int AccessDeniedWindowMinutes,
    bool AlertOnPrivilegedChanges,
    bool AlertOnSupportActions,
    DateTime UpdatedAtUtc
)
{
    public static SecurityAlertPolicyView From(SecurityAlertPolicy policy) =>
        new(
            policy.FailedLoginsPerAccount,
            policy.FailedLoginsPerIp,
            policy.FailedLoginWindowMinutes,
            policy.AccessDeniedPerUser,
            policy.AccessDeniedWindowMinutes,
            policy.AlertOnPrivilegedChanges,
            policy.AlertOnSupportActions,
            policy.UpdatedAtUtc
        );
}

public sealed record ListPlatformSecurityAlertsQuery(
    string? Kind = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int Size = 50,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetSecurityAlertPolicyQuery;

public sealed record UpdateSecurityAlertPolicyCommand(
    SecurityAlertThresholds Thresholds,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class SecurityAlertErrors
{
    public static readonly Error UnknownKind = new("SecurityAlert.UnknownKind", "The alert type is not valid.");
}

/// <summary>SP-37: alertas de seguridad registradas (máx. 31 días por consulta). Lectura sensible auditada.</summary>
public static class ListPlatformSecurityAlertsHandler
{
    public const string ListedAction = "security.alerts.listed";

    public static async Task<Result<PagedResult<PlatformSecurityAlertResponse>>> Handle(
        ListPlatformSecurityAlertsQuery query,
        ISecurityAlertStore alerts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<PagedResult<PlatformSecurityAlertResponse>>(PlatformSecurityErrors.Pagination);

        var to = query.ToUtc ?? DateTime.UtcNow;
        var from = query.FromUtc ?? to - PlatformSecurityEvents.DefaultRange;
        if (from > to || to - from > PlatformSecurityEvents.MaxRange)
            return Result.Failure<PagedResult<PlatformSecurityAlertResponse>>(PlatformSecurityErrors.RangeTooLong);

        var kind = string.IsNullOrWhiteSpace(query.Kind) ? null : query.Kind.Trim();
        if (kind is not null && !SecurityAlertKind.All.Contains(kind))
            return Result.Failure<PagedResult<PlatformSecurityAlertResponse>>(SecurityAlertErrors.UnknownKind);

        var page = await alerts.ListAsync(kind, from, to, query.Page, query.Size, ct);
        var items = page
            .Items.Select(alert => new PlatformSecurityAlertResponse(
                alert.Id,
                alert.Kind,
                alert.SubjectTenantId,
                alert.SubjectUserId,
                PlatformOffice.MaskIp(alert.SubjectIp),
                alert.Count,
                alert.WindowMinutes,
                alert.Detail,
                alert.DetectedAtUtc
            ))
            .ToList();

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ListedAction, "SecurityAlerts", "all")
            {
                After = new
                {
                    kind,
                    fromUtc = from,
                    toUtc = to,
                    rowCount = items.Count,
                },
            },
            unitOfWork,
            bus,
            ct
        );
        if (audit.IsFailure)
            return Result.Failure<PagedResult<PlatformSecurityAlertResponse>>(audit.Error);

        return Result.Success(
            new PagedResult<PlatformSecurityAlertResponse>(items, page.Page, page.Size, page.TotalCount)
        );
    }
}

public static class GetSecurityAlertPolicyHandler
{
    public static async Task<Result<SecurityAlertPolicyView>> Handle(
        GetSecurityAlertPolicyQuery query,
        ISecurityAlertStore alerts,
        CancellationToken ct
    ) =>
        Result.Success(
            SecurityAlertPolicyView.From(
                await alerts.GetPolicyAsync(ct) ?? SecurityAlertPolicy.CreateDefault(DateTime.UtcNow)
            )
        );
}

/// <summary>Valida con el dominio y guarda la política con su registro de operador (antes, después y motivo).</summary>
public static class UpdateSecurityAlertPolicyHandler
{
    public const string UpdatedAction = "security_alert_policy.updated";

    public static async Task<Result<SecurityAlertPolicyView>> Handle(
        UpdateSecurityAlertPolicyCommand command,
        ISecurityAlertStore alerts,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var stored = await alerts.GetPolicyAsync(ct);
        var policy = stored ?? SecurityAlertPolicy.CreateDefault(nowUtc);
        var before = policy.Thresholds;

        var changed = policy.Change(command.Thresholds, command.Reason, command.ActorUserId, nowUtc);
        if (changed.IsFailure)
            return Result.Failure<SecurityAlertPolicyView>(changed.Error);

        var operatorAudit = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(UpdatedAction, nameof(SecurityAlertPolicy), SecurityAlertPolicy.GlobalId)
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = before,
                After = policy.Thresholds,
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<SecurityAlertPolicyView>(operatorAudit.Error);

        if (stored is null)
            await alerts.AddPolicyAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(SecurityAlertPolicyView.From(policy));
    }
}
