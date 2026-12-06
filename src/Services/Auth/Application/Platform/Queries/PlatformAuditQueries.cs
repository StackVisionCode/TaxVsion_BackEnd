using System.Globalization;
using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Queries;

/// <summary>Fila de la auditoría. Los procesos automáticos (actor = oficina de plataforma) salen como «System».</summary>
public sealed record PlatformAuditEntryResponse(
    Guid Id,
    Guid EventId,
    string Actor,
    Guid? OperatorUserId,
    string Action,
    string ResourceType,
    string ResourceId,
    Guid? TargetTenantId,
    string Outcome,
    string? Reason,
    string? TicketId,
    string? BeforeJson,
    string? AfterJson,
    bool IsSensitiveRead,
    string? IpMasked,
    string SourceService,
    string? CorrelationId,
    DateTime OccurredAtUtc,
    DateTime RecordedAtUtc
)
{
    public const string SystemActor = "System";
    public const string OperatorActor = "Operator";

    public static PlatformAuditEntryResponse From(PlatformAuditEntry entry)
    {
        var isSystem = entry.OperatorUserId == PlatformTenant.Id;
        return new(
            entry.Id,
            entry.EventId,
            isSystem ? SystemActor : OperatorActor,
            isSystem ? null : entry.OperatorUserId,
            entry.Action,
            entry.ResourceType,
            entry.ResourceId,
            entry.TargetTenantId,
            entry.Outcome,
            entry.Reason,
            entry.TicketId,
            entry.BeforeJson,
            entry.AfterJson,
            entry.IsSensitiveRead,
            entry.IpMasked,
            entry.SourceService,
            entry.CorrelationId,
            entry.OccurredAtUtc,
            entry.RecordedAtUtc
        );
    }
}

public sealed record ListPlatformAuditQuery(
    Guid RequestedByUserId,
    Guid? OperatorUserId = null,
    Guid? TargetTenantId = null,
    string? Action = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int Size = 50
);

public sealed record ExportPlatformAuditCommand(
    Guid RequestedByUserId,
    DateTime FromUtc,
    DateTime ToUtc,
    Guid? OperatorUserId = null,
    Guid? TargetTenantId = null,
    string? Action = null
);

/// <summary>Filas listas para CSV (ya sin fórmulas); el CSV lo escribe la Api.</summary>
public sealed record PlatformAuditExport(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    string FileName
);

public static class PlatformAuditErrors
{
    public static readonly Error RangeInvalid = new(
        "Platform.AuditRangeInvalid",
        "The start of the range must be before its end."
    );

    public static readonly Error ExportRangeTooLong = new(
        "Platform.AuditExportRangeTooLong",
        "An audit export can cover at most 31 days."
    );

    public static readonly Error ExportTooLarge = new(
        "Platform.AuditExportTooLarge",
        "The export has more than 50,000 rows. Narrow the range or the filters."
    );
}

/// <summary>Partes comunes: filtros y el registro de la propia lectura (lectura sensible).</summary>
public static class PlatformAuditHandlers
{
    public const string ListedAction = "platform.audit.listed";
    public const string ExportedAction = "platform.audit.exported";

    internal static PlatformAuditFilter Filter(
        Guid? operatorUserId,
        Guid? targetTenantId,
        string? action,
        DateTime? fromUtc,
        DateTime? toUtc
    ) => new(operatorUserId, targetTenantId, string.IsNullOrWhiteSpace(action) ? null : action.Trim(), fromUtc, toUtc);

    /// <summary>Guarda y después publica el registro por el bus del handler (outbox).</summary>
    internal static async Task<Result> RecordReadAsync(
        string action,
        Guid operatorUserId,
        PlatformAuditFilter filter,
        IRequestContext request,
        ICorrelationContext correlation,
        PlatformAuditOptions options,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var audit = PlatformOperatorAudit.BuildFor(
            options,
            operatorUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(action, "PlatformAudit", "operator-audit")
            {
                CorrelationId = correlation.CorrelationId,
                IsSensitiveRead = true,
                After = filter,
            }
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);
        if (audit.Value is null)
            return Result.Success();

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(audit.Value);
        return Result.Success();
    }
}

public static class ListPlatformAuditHandler
{
    public const int MaxPageSize = 100;

    public static async Task<Result<PagedResult<PlatformAuditEntryResponse>>> Handle(
        ListPlatformAuditQuery query,
        IPlatformAuditReader reader,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (query.FromUtc is { } from && query.ToUtc is { } to && from > to)
            return Result.Failure<PagedResult<PlatformAuditEntryResponse>>(PlatformAuditErrors.RangeInvalid);

        var filter = PlatformAuditHandlers.Filter(
            query.OperatorUserId,
            query.TargetTenantId,
            query.Action,
            query.FromUtc,
            query.ToUtc
        );
        var page = await reader.ListAsync(filter, Math.Max(1, query.Page), Math.Clamp(query.Size, 1, MaxPageSize), ct);

        var recorded = await PlatformAuditHandlers.RecordReadAsync(
            PlatformAuditHandlers.ListedAction,
            query.RequestedByUserId,
            filter,
            request,
            correlation,
            auditOptions.Value,
            unitOfWork,
            bus,
            ct
        );
        if (recorded.IsFailure)
            return Result.Failure<PagedResult<PlatformAuditEntryResponse>>(recorded.Error);

        return Result.Success(
            new PagedResult<PlatformAuditEntryResponse>(
                page.Items.Select(PlatformAuditEntryResponse.From).ToList(),
                page.Page,
                page.Size,
                page.TotalCount
            )
        );
    }
}

public static class ExportPlatformAuditHandler
{
    public const int MaxRows = 50_000;
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);

    public static readonly IReadOnlyList<string> Headers =
    [
        "OccurredAtUtc",
        "RecordedAtUtc",
        "Actor",
        "OperatorUserId",
        "Action",
        "ResourceType",
        "ResourceId",
        "TargetTenantId",
        "Outcome",
        "Reason",
        "TicketId",
        "IsSensitiveRead",
        "IpMasked",
        "SourceService",
        "CorrelationId",
        "Before",
        "After",
        "EventId",
    ];

    public static async Task<Result<PlatformAuditExport>> Handle(
        ExportPlatformAuditCommand command,
        IPlatformAuditReader reader,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (command.FromUtc >= command.ToUtc)
            return Result.Failure<PlatformAuditExport>(PlatformAuditErrors.RangeInvalid);
        if (command.ToUtc - command.FromUtc > MaxRange)
            return Result.Failure<PlatformAuditExport>(PlatformAuditErrors.ExportRangeTooLong);

        var filter = PlatformAuditHandlers.Filter(
            command.OperatorUserId,
            command.TargetTenantId,
            command.Action,
            command.FromUtc,
            command.ToUtc
        );
        // Una fila de más basta para saber que se pasa del tope.
        var entries = await reader.ExportAsync(filter, MaxRows + 1, ct);
        if (entries.Count > MaxRows)
            return Result.Failure<PlatformAuditExport>(PlatformAuditErrors.ExportTooLarge);

        var recorded = await PlatformAuditHandlers.RecordReadAsync(
            PlatformAuditHandlers.ExportedAction,
            command.RequestedByUserId,
            filter,
            request,
            correlation,
            auditOptions.Value,
            unitOfWork,
            bus,
            ct
        );
        if (recorded.IsFailure)
            return Result.Failure<PlatformAuditExport>(recorded.Error);

        var rows = entries.Select(entry => Row(PlatformAuditEntryResponse.From(entry))).ToList();
        var fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"platform-audit-{command.FromUtc:yyyyMMdd}-{command.ToUtc:yyyyMMdd}.csv"
        );
        return Result.Success(new PlatformAuditExport(Headers, rows, fileName));
    }

    private static IReadOnlyList<string?> Row(PlatformAuditEntryResponse entry) =>
        [
            entry.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture),
            entry.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            entry.Actor,
            entry.OperatorUserId?.ToString(),
            Safe(entry.Action),
            Safe(entry.ResourceType),
            Safe(entry.ResourceId),
            entry.TargetTenantId?.ToString(),
            Safe(entry.Outcome),
            Safe(entry.Reason),
            Safe(entry.TicketId),
            entry.IsSensitiveRead ? "true" : "false",
            Safe(entry.IpMasked),
            Safe(entry.SourceService),
            Safe(entry.CorrelationId),
            Safe(entry.BeforeJson),
            Safe(entry.AfterJson),
            entry.EventId.ToString(),
        ];

    // Excel ejecuta como fórmula lo que empieza con = + - @ (o tab/CR): se antepone un apóstrofo.
    internal static string? Safe(string? value) =>
        value is { Length: > 0 } && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
}
