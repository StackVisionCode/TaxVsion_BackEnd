using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.OfficeExports;

/// <summary>Acciones del pedido de exportación en la auditoría de plataforma y en la de la oficina.</summary>
public static class OfficeExportAudit
{
    public const string Resource = "OfficeExportRequest";

    public const string Released = "office_export.released";
    public const string Declined = "office_export.declined";
    public const string PolicyUpdated = "office_export.policy_updated";

    public const string OfficeRequested = "auth.office_export.requested";
    public const string OfficeReleased = "auth.office_export.released";
    public const string OfficeDeclined = "auth.office_export.declined";
    public const string OfficeWithdrawn = "auth.office_export.withdrawn";
}

/// <summary>Piezas comunes: en qué estado está la oficina, la auditoría, los eventos y la vista de la consola.</summary>
internal static class OfficeExportWrites
{
    /// <summary>Solo se pide desde una oficina bloqueada por no pagar o cerrada con su ventana abierta.</summary>
    public static OfficeExportOfficeState? StateOf(Tenant tenant, DateTime nowUtc)
    {
        if (tenant.IsActive)
            return tenant.BillingAccessBlocked ? OfficeExportOfficeState.Blocked : null;
        return tenant.IsExportWindowOpen(nowUtc) ? OfficeExportOfficeState.Closed : null;
    }

    /// <summary>Inicio de la ventana de la oficina cerrada; para una activa no se usa.</summary>
    public static DateTime ClosedSince(Tenant tenant) =>
        tenant.ExportWindowEndsAtUtc?.AddDays(-ClosedTenantExportWindow.Days) ?? DateTime.MinValue;

    public static Task RecordOfficeAsync(
        IAuthAuditWriter audit,
        IRequestContext? request,
        string? correlationId,
        OfficeExportRequest exportRequest,
        Guid? actorUserId,
        string action,
        CancellationToken ct
    ) =>
        audit.AddAsync(
            AuthAuditLog.Record(
                exportRequest.OfficeTenantId,
                actorUserId,
                action,
                true,
                request?.IpAddress,
                request?.UserAgent,
                correlationId,
                targetType: OfficeExportAudit.Resource,
                targetId: exportRequest.Id,
                detailsJson: JsonSerializer.Serialize(
                    new
                    {
                        officeState = exportRequest.OfficeState.ToString(),
                        purpose = exportRequest.Purpose.ToString(),
                        status = exportRequest.Status.ToString(),
                        releasedUntilUtc = exportRequest.ReleasedUntilUtc,
                        declineReason = exportRequest.DeclineReason?.ToString(),
                    }
                ),
                actorType: request?.ActorType
            ),
            ct
        );

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        OfficeExportRequest request,
        object? before
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, OfficeExportAudit.Resource, request.Id.ToString())
            {
                TargetTenantId = request.OfficeTenantId,
                Reason = AuthOperatorAudit.ReasonOf(request.OperatorNote),
                TicketId = request.TicketNumber,
                Before = before,
                After = Snapshot(request),
            }
        );

    public static object Snapshot(OfficeExportRequest request) =>
        new
        {
            status = request.Status.ToString(),
            officeState = request.OfficeState.ToString(),
            releasedUntilUtc = request.ReleasedUntilUtc,
            declineReason = request.DeclineReason?.ToString(),
        };

    public static OfficeExportRequestedIntegrationEvent Requested(
        OfficeExportRequest request,
        Tenant office,
        string requestedByName,
        bool isReminder,
        string correlationId
    ) =>
        new()
        {
            TenantId = PlatformTenant.Id,
            CorrelationId = correlationId,
            RequestId = request.Id,
            OfficeTenantId = request.OfficeTenantId,
            OfficeName = office.Name,
            TicketNumber = request.TicketNumber,
            OfficeState = request.OfficeState.ToString(),
            RequestedByName = requestedByName,
            RequestedAtUtc = request.RequestedAtUtc,
            IsReminder = isReminder,
        };

    public static OfficeExportStateChangedIntegrationEvent StateChanged(
        OfficeExportRequest request,
        string correlationId
    ) =>
        new()
        {
            TenantId = request.OfficeTenantId,
            CorrelationId = correlationId,
            RequestId = request.Id,
            OfficeTenantId = request.OfficeTenantId,
            RequestedAtUtc = request.RequestedAtUtc,
            ResolvedAtUtc = request.ResolvedAtUtc,
            ReleasedUntilUtc = request.ReleasedUntilUtc,
        };

    public static OfficeExportDecidedIntegrationEvent Decided(
        OfficeExportRequest request,
        Tenant office,
        User requester,
        IPlatformSettings platform,
        string correlationId
    ) =>
        new()
        {
            TenantId = request.OfficeTenantId,
            CorrelationId = correlationId,
            RequestId = request.Id,
            UserId = requester.Id,
            Email = requester.Email,
            FirstName = requester.Name,
            OfficeName = office.Name,
            OfficeHost = platform.Current.TenantHost(office.SubDomain),
            TicketNumber = request.TicketNumber,
            Released = request.Status == OfficeExportRequestStatus.Released,
            ReleasedUntilUtc = request.ReleasedUntilUtc,
            DeclineReason = request.DeclineReason?.ToString(),
        };

    public static string NameOf(User user) => $"{user.Name} {user.LastName}".Trim();

    public static async Task<IReadOnlyList<OfficeExportRequestView>> ViewsAsync(
        IReadOnlyList<OfficeExportRequest> requests,
        IOfficeExportRepository exports,
        ITenantRegistry tenants,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (requests.Count == 0)
            return [];
        var policy = await exports.GetPolicyAsync(ct) ?? OfficeExportPolicy.CreateDefault(nowUtc);
        var users = await exports.GetUsersAsync(
            [.. requests.Select(r => r.RequestedByUserId), .. requests.Select(r => r.ResolvedByUserId).OfType<Guid>()],
            ct
        );
        var offices = new Dictionary<Guid, Tenant?>();
        foreach (var officeId in requests.Select(r => r.OfficeTenantId).Distinct())
            offices[officeId] = await tenants.GetByIdAsync(officeId, ct);

        return
        [
            .. requests.Select(r =>
                View(
                    r,
                    offices[r.OfficeTenantId],
                    users.GetValueOrDefault(r.RequestedByUserId),
                    r.ResolvedByUserId is { } id ? users.GetValueOrDefault(id) : null,
                    policy,
                    nowUtc
                )
            ),
        ];
    }

    private static OfficeExportRequestView View(
        OfficeExportRequest request,
        Tenant? office,
        User? requester,
        User? resolver,
        OfficeExportPolicy policy,
        DateTime nowUtc
    ) =>
        new(
            request.Id,
            request.TicketNumber,
            request.Status,
            request.OfficeTenantId,
            office?.Name ?? string.Empty,
            office?.SubDomain ?? string.Empty,
            request.OfficeState,
            office?.BillingBlockReason,
            office?.EffectiveExportWindowEndsAtUtc,
            request.Purpose,
            request.Note,
            request.RequestedAtUtc,
            request.RequestedByUserId,
            requester is null ? string.Empty : NameOf(requester),
            requester?.Email ?? string.Empty,
            requester?.PhoneNumber,
            requester?.IsOwner ?? false,
            requester?.MfaEnabled ?? false,
            requester?.IsActive ?? false,
            request.ResolvedAtUtc,
            resolver is null ? null : NameOf(resolver),
            request.ReleasedUntilUtc,
            request.DeclineReason,
            request.OperatorNote,
            request.IsPending && nowUtc - request.RequestedAtUtc >= TimeSpan.FromDays(policy.ReminderDays)
        );
}
