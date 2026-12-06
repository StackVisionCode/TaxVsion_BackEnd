using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Domain.Audit;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Security;

/// <summary>Sesión viva como metadato: IP enmascarada, sin agente ni ubicación.</summary>
public sealed record PlatformSessionResponse(
    Guid SessionId,
    Guid TenantId,
    Guid UserId,
    string Channel,
    string? DeviceName,
    string? MaskedIp,
    DateTime StartedAtUtc,
    DateTime LastSeenAtUtc
);

/// <summary>Evento de seguridad sin detalles ni agente; IP enmascarada.</summary>
public sealed record PlatformSecurityEventResponse(
    Guid Id,
    Guid TenantId,
    Guid? UserId,
    string Action,
    bool Success,
    string? ActorType,
    string? TargetType,
    Guid? TargetId,
    string? MaskedIp,
    DateTime OccurredAtUtc
);

public sealed record ListPlatformSessionsQuery(
    Guid? TenantId = null,
    Guid? UserId = null,
    int Page = 1,
    int Size = 50,
    PlatformOperatorStamp? Operator = null
);

public sealed record ListPlatformSecurityEventsQuery(
    Guid? TenantId = null,
    string? Action = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int Size = 50,
    PlatformOperatorStamp? Operator = null
);

public static class PlatformSecurityErrors
{
    public static readonly Error Pagination = new("Query.Pagination", "Page must be >= 1 and size between 1 and 100.");

    public static readonly Error RangeTooLong = new(
        "Platform.SecurityEventsRangeTooLong",
        "Security events can cover at most 31 days."
    );

    public static readonly Error UnknownAction = new(
        "Platform.SecurityEventUnknown",
        "The action is not a security event."
    );
}

/// <summary>Las acciones de la auditoría de Auth que cuentan como evento de seguridad.</summary>
public static class PlatformSecurityEvents
{
    public static readonly IReadOnlyList<string> Actions =
    [
        AuthAuditAction.LoginFailed,
        AuthAuditAction.LoginLockedOut,
        AuthAuditAction.MfaFailed,
        AuthAuditAction.MfaDisabled,
        AuthAuditAction.MfaResetByOffice,
        AuthAuditAction.TokenReuseDetected,
        AuthAuditAction.RefreshTokenHostMismatch,
        AuthAuditAction.RefreshTokenSurfaceMismatch,
        AuthAuditAction.AllSessionsRevoked,
        AuthAuditAction.PasswordChanged,
        AuthAuditAction.PasswordResetCompleted,
        AuthAuditAction.UserSecured,
        AuthAuditAction.CredentialAdminDenied,
        AuthAuditAction.EmailChanged,
        AuthAuditAction.ReauthenticationFailed,
        AuthAuditAction.RateLimitBlocked,
        AuthAuditAction.TenantResolutionFailed,
        AuthAuditAction.ClosedTenantExportLogin,
    ];

    public static readonly TimeSpan DefaultRange = TimeSpan.FromDays(7);
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);
}

/// <summary>V2-F5-L07: sesiones vivas de todas las oficinas o de una. Lectura sensible auditada.</summary>
public static class ListPlatformSessionsHandler
{
    public const string ListedAction = "security.sessions.listed";

    public static async Task<Result<PagedResult<PlatformSessionResponse>>> Handle(
        ListPlatformSessionsQuery query,
        IPlatformSecurityReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<PagedResult<PlatformSessionResponse>>(PlatformSecurityErrors.Pagination);

        var page = await reader.ListActiveSessionsAsync(query.TenantId, query.UserId, query.Page, query.Size, ct);
        var items = page
            .Items.Select(row => new PlatformSessionResponse(
                row.SessionId,
                row.TenantId,
                row.UserId,
                row.Channel.ToString(),
                row.DeviceName,
                PlatformOffice.MaskIp(row.IpAddress),
                row.StartedAtUtc,
                row.LastSeenAtUtc
            ))
            .ToList();

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ListedAction, "Sessions", query.TenantId?.ToString() ?? "all")
            {
                TargetTenantId = query.TenantId,
                After = new { userId = query.UserId, rowCount = items.Count },
            },
            unitOfWork,
            bus,
            ct
        );
        if (audit.IsFailure)
            return Result.Failure<PagedResult<PlatformSessionResponse>>(audit.Error);

        return Result.Success(new PagedResult<PlatformSessionResponse>(items, page.Page, page.Size, page.TotalCount));
    }
}

/// <summary>V2-F5-L07: eventos de seguridad de todas las oficinas o de una (máx. 31 días). Lectura sensible auditada.</summary>
public static class ListPlatformSecurityEventsHandler
{
    public const string ListedAction = "security.events.listed";

    public static async Task<Result<PagedResult<PlatformSecurityEventResponse>>> Handle(
        ListPlatformSecurityEventsQuery query,
        IPlatformSecurityReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.Size is < 1 or > 100)
            return Result.Failure<PagedResult<PlatformSecurityEventResponse>>(PlatformSecurityErrors.Pagination);

        var to = query.ToUtc ?? DateTime.UtcNow;
        var from = query.FromUtc ?? to - PlatformSecurityEvents.DefaultRange;
        if (from > to || to - from > PlatformSecurityEvents.MaxRange)
            return Result.Failure<PagedResult<PlatformSecurityEventResponse>>(PlatformSecurityErrors.RangeTooLong);

        var action = string.IsNullOrWhiteSpace(query.Action) ? null : query.Action.Trim();
        if (action is not null && !PlatformSecurityEvents.Actions.Contains(action))
            return Result.Failure<PagedResult<PlatformSecurityEventResponse>>(PlatformSecurityErrors.UnknownAction);

        var page = await reader.ListSecurityEventsAsync(
            query.TenantId,
            action is null ? PlatformSecurityEvents.Actions : [action],
            from,
            to,
            query.Page,
            query.Size,
            ct
        );
        var items = page
            .Items.Select(row => new PlatformSecurityEventResponse(
                row.Id,
                row.TenantId,
                row.UserId,
                row.Action,
                row.Success,
                row.ActorType,
                row.TargetType,
                row.TargetId,
                PlatformOffice.MaskIp(row.IpAddress),
                row.OccurredAtUtc
            ))
            .ToList();

        var audit = await PlatformOffice.RecordSensitiveReadAsync(
            query.Operator,
            new PlatformOperatorAction(ListedAction, "SecurityEvents", query.TenantId?.ToString() ?? "all")
            {
                TargetTenantId = query.TenantId,
                After = new
                {
                    action,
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
            return Result.Failure<PagedResult<PlatformSecurityEventResponse>>(audit.Error);

        return Result.Success(
            new PagedResult<PlatformSecurityEventResponse>(items, page.Page, page.Size, page.TotalCount)
        );
    }
}
