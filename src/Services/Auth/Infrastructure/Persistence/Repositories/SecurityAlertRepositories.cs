using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>SP-37: política y alertas de seguridad. Son de la plataforma: no llevan filtro de oficina.</summary>
public sealed class SecurityAlertStore(AuthDbContext db) : ISecurityAlertStore
{
    public Task<SecurityAlertPolicy?> GetPolicyAsync(CancellationToken ct = default) =>
        db.SecurityAlertPolicies.FirstOrDefaultAsync(policy => policy.Id == SecurityAlertPolicy.GlobalId, ct);

    public async Task AddPolicyAsync(SecurityAlertPolicy policy, CancellationToken ct = default) =>
        await db.SecurityAlertPolicies.AddAsync(policy, ct);

    public Task<bool> ExistsAsync(string dedupeKey, CancellationToken ct = default) =>
        db.PlatformSecurityAlerts.AnyAsync(alert => alert.DedupeKey == dedupeKey, ct);

    public Task<bool> RaisedSinceAsync(
        string kind,
        string subjectKey,
        DateTime sinceUtc,
        CancellationToken ct = default
    ) =>
        db.PlatformSecurityAlerts.AnyAsync(
            alert => alert.Kind == kind && alert.SubjectKey == subjectKey && alert.DetectedAtUtc >= sinceUtc,
            ct
        );

    public async Task AddAsync(PlatformSecurityAlert alert, CancellationToken ct = default) =>
        await db.PlatformSecurityAlerts.AddAsync(alert, ct);

    public async Task<PagedResult<PlatformSecurityAlert>> ListAsync(
        string? kind,
        DateTime fromUtc,
        DateTime toUtc,
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        var query = db
            .PlatformSecurityAlerts.AsNoTracking()
            .Where(alert => alert.DetectedAtUtc >= fromUtc && alert.DetectedAtUtc <= toUtc);
        if (kind is not null)
            query = query.Where(alert => alert.Kind == kind);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(alert => alert.DetectedAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);
        return new PagedResult<PlatformSecurityAlert>(items, page, size, total);
    }
}

/// <summary>
/// SP-37: lee la auditoría de Auth de todas las oficinas (el barrido corre en la oficina de plataforma) y la señal de
/// accesos denegados en Redis. Sin Redis, esa regla no detecta nada.
/// </summary>
public sealed class SecurityAlertSignals(AuthDbContext db, IServiceProvider services) : ISecurityAlertSignals
{
    private static readonly string[] FailedSignIns = [AuthAuditAction.LoginFailed, AuthAuditAction.MfaFailed];

    public async Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByAccountAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    ) =>
        await db
            // IgnoreQueryFilters: el barrido cuenta los fallos de todas las oficinas
            .AuthAuditLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => FailedSignIns.Contains(log.Action) && log.OccurredAtUtc >= sinceUtc && log.UserId != null)
            .GroupBy(log => new { log.TenantId, log.UserId })
            .Where(group => group.Count() >= minimum)
            .Select(group => new SecuritySubjectCount(group.Key.TenantId, group.Key.UserId, null, group.Count()))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByIpAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    ) =>
        await db
            // IgnoreQueryFilters: una IP prueba cuentas de varias oficinas
            .AuthAuditLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => FailedSignIns.Contains(log.Action) && log.OccurredAtUtc >= sinceUtc && log.IpAddress != null)
            .GroupBy(log => log.IpAddress)
            .Where(group => group.Count() >= minimum)
            .Select(group => new SecuritySubjectCount(null, null, group.Key, group.Count()))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SecuritySubjectCount>> AccessDeniedByUserAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    )
    {
        var redis = services.GetService<IConnectionMultiplexer>();
        if (redis is null)
            return [];

        var totals = await AccessDenialBuckets.ReadAsync(redis.GetDatabase(), sinceUtc, DateTime.UtcNow);
        return totals
            .Where(entry => entry.Value >= minimum)
            .Select(entry => new SecuritySubjectCount(entry.Key.TenantId, entry.Key.UserId, null, entry.Value))
            .ToList();
    }

    public async Task<IReadOnlyList<SecurityRoleChange>> RoleChangesAsync(DateTime sinceUtc, CancellationToken ct)
    {
        var changes = await db
            // IgnoreQueryFilters: cambios de rol de todas las oficinas
            .AuthAuditLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log =>
                log.Action == AuthAuditAction.UserRolesChanged
                && log.Success
                && log.OccurredAtUtc >= sinceUtc
                && log.TargetId != null
            )
            .Select(log => new
            {
                log.Id,
                log.TenantId,
                TargetId = log.TargetId!.Value,
                log.DetailsJson,
                log.OccurredAtUtc,
            })
            .ToListAsync(ct);

        var result = new List<SecurityRoleChange>(changes.Count);
        foreach (var change in changes)
        {
            var previous = await db
                // IgnoreQueryFilters: el cambio anterior de la misma cuenta, con su oficina en el predicado
                .AuthAuditLogs.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(log =>
                    log.TenantId == change.TenantId
                    && log.TargetId == change.TargetId
                    && log.Action == AuthAuditAction.UserRolesChanged
                    && log.Success
                    && log.OccurredAtUtc < change.OccurredAtUtc
                )
                .OrderByDescending(log => log.OccurredAtUtc)
                .Select(log => log.DetailsJson)
                .FirstOrDefaultAsync(ct);

            result.Add(
                new SecurityRoleChange(
                    change.Id,
                    change.TenantId,
                    change.TargetId,
                    RolesOf(change.DetailsJson) ?? [],
                    previous is null ? null : RolesOf(previous) ?? []
                )
            );
        }

        return result;
    }

    public Task<IReadOnlyList<SecurityAuditFact>> OwnershipTransfersAcceptedAsync(
        DateTime sinceUtc,
        CancellationToken ct
    ) => FactsAsync(OwnershipAudit.TransferAccepted, sinceUtc, ToUserOf, ct);

    public Task<IReadOnlyList<SecurityAuditFact>> AdminsRestoredAsync(DateTime sinceUtc, CancellationToken ct) =>
        FactsAsync(AuthAuditAction.UserRestoredAsTenantAdmin, sinceUtc, _ => null, ct);

    public async Task<IReadOnlyList<SecuritySupportAction>> SupportActionsAsync(DateTime sinceUtc, CancellationToken ct)
    {
        var rows = await db
            .IdentitySupportRequests.AsNoTracking()
            .Where(request =>
                request.RequestedAtUtc >= sinceUtc
                || (request.Status == IdentitySupportRequestStatus.Applied && request.ClosedAtUtc >= sinceUtc)
            )
            .Select(request => new
            {
                request.Id,
                request.TargetTenantId,
                request.TargetUserId,
                request.Kind,
                request.Status,
                request.RequestedAtUtc,
                request.ClosedAtUtc,
            })
            .ToListAsync(ct);

        var actions = new List<SecuritySupportAction>();
        foreach (var row in rows)
        {
            if (row.RequestedAtUtc >= sinceUtc)
                actions.Add(
                    new SecuritySupportAction(row.Id, row.TargetTenantId, row.TargetUserId, row.Kind.ToString(), false)
                );
            if (row.Status == IdentitySupportRequestStatus.Applied && row.ClosedAtUtc >= sinceUtc)
                actions.Add(
                    new SecuritySupportAction(row.Id, row.TargetTenantId, row.TargetUserId, row.Kind.ToString(), true)
                );
        }

        return actions;
    }

    private async Task<IReadOnlyList<SecurityAuditFact>> FactsAsync(
        string action,
        DateTime sinceUtc,
        Func<string?, Guid?> userOf,
        CancellationToken ct
    )
    {
        var rows = await db
            // IgnoreQueryFilters: hechos de todas las oficinas
            .AuthAuditLogs.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(log => log.Action == action && log.Success && log.OccurredAtUtc >= sinceUtc)
            .Select(log => new
            {
                log.Id,
                log.TenantId,
                log.TargetId,
                log.DetailsJson,
            })
            .ToListAsync(ct);
        return rows.Select(row => new SecurityAuditFact(row.Id, row.TenantId, userOf(row.DetailsJson) ?? row.TargetId))
            .ToList();
    }

    private static IReadOnlyList<string>? RolesOf(string? detailsJson) =>
        Read(
            detailsJson,
            root =>
                root.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
                    ? roles
                        .EnumerateArray()
                        .Where(role => role.ValueKind == JsonValueKind.String)
                        .Select(role => role.GetString()!)
                        .ToList()
                    : null
        );

    // La transferencia aceptada guarda en sus detalles a quién pasó la oficina.
    private static Guid? ToUserOf(string? detailsJson) =>
        Read(
            detailsJson,
            root => root.TryGetProperty("toUserId", out var value) && value.TryGetGuid(out var id) ? (Guid?)id : null
        );

    private static T? Read<T>(string? json, Func<JsonElement, T?> read)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
