using System.Text.Json.Serialization;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Application.Administration;

public sealed record StorageUsageResponse(
    string PlanCode,
    long UsedBytes,
    long ReservedBytes,
    long MaxBytes,
    long AvailableBytes,
    long MaxFileSizeBytes,
    bool IsSuspended,
    bool AllowPublicShareLinks,
    // Solo con ?breakdown=true; sin él la respuesta queda igual que antes.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CategoryUsage>? ByCategory =
        null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TrashUsage? Trash = null
);

public sealed record GetStorageUsageQuery(Guid TenantId, bool IncludeBreakdown = false);

public sealed record StoragePolicyResponse(
    string ProviderId,
    IReadOnlyList<string> AvailableProviders,
    // Los que el tenant tiene conectados de verdad (AvailableProviders son los que se pueden elegir).
    IReadOnlyList<string> ConnectedProviders,
    string Mode,
    string? BackupFrequency,
    string? BackupTime,
    string? BackupTimeZoneId,
    // External Drive (aditivos): sin el derecho, solo "crm"; un modo de copia solo corre con conexión Active.
    bool ExternalDriveEntitled = true,
    IReadOnlyList<string>? ActiveProviders = null
);

public sealed record GetStoragePolicyQuery(Guid TenantId);

public static class GetStoragePolicyHandler
{
    public static async Task<Result<StoragePolicyResponse>> Handle(
        GetStoragePolicyQuery query,
        IStoragePolicyRepository policies,
        ITenantCloudConnectionRepository connections,
        ExternalDriveEntitlement entitlement,
        CancellationToken ct
    )
    {
        var policy = await policies.GetAsync(query.TenantId, ct);
        var connectedProviders = await policies.ListConnectedProviderIdsAsync(query.TenantId, ct);
        var activeProviders = (await connections.ListByTenantAsync(query.TenantId, ct))
            .Where(connection => connection.IsActive)
            .Select(connection => connection.Provider)
            .ToArray();
        var availableProviders = new[] { "google-drive", "onedrive" }
            .Concat(connectedProviders)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return Result.Success(
            new StoragePolicyResponse(
                policy?.ProviderId ?? "google-drive",
                availableProviders,
                connectedProviders,
                policy?.Mode ?? "crm",
                policy?.BackupFrequency,
                policy?.BackupTime,
                policy?.BackupTimeZoneId,
                await entitlement.IsEntitledAsync(query.TenantId, ct),
                activeProviders
            )
        );
    }
}

public static class GetStorageUsageHandler
{
    public static async Task<Result<StorageUsageResponse>> Handle(
        GetStorageUsageQuery query,
        IStorageLimitRepository limits,
        IStorageBreakdownReader breakdowns,
        CancellationToken ct
    )
    {
        var limit = await limits.GetAsync(query.TenantId, ct);
        if (limit is null)
            return Result.Failure<StorageUsageResponse>(QuotaErrors.NotProvisioned);
        var breakdown = query.IncludeBreakdown ? await breakdowns.ReadAsync(query.TenantId, ct) : null;
        return Result.Success(
            new StorageUsageResponse(
                limit.PlanCode,
                limit.UsedBytes,
                limit.ReservedBytes,
                limit.MaxBytes,
                Math.Max(0, limit.MaxBytes - limit.UsedBytes - limit.ReservedBytes),
                limit.MaxFileSizeBytes,
                limit.IsSuspended,
                limit.AllowPublicShareLinks,
                breakdown?.ByCategory,
                breakdown?.Trash
            )
        );
    }
}

public sealed record AuditEntryResponse(
    Guid Id,
    Guid? FileId,
    Guid ActorId,
    string Action,
    string Outcome,
    string? IpAddress,
    string CorrelationId,
    string? Details,
    DateTime OccurredAtUtc
);

public sealed record ListStorageAuditQuery(Guid TenantId, int Skip, int Take);

public static class ListStorageAuditHandler
{
    public static async Task<IReadOnlyList<AuditEntryResponse>> Handle(
        ListStorageAuditQuery query,
        IStorageAuditRepository audit,
        CancellationToken ct
    ) =>
        (await audit.ListAsync(query.TenantId, Math.Max(0, query.Skip), Math.Clamp(query.Take, 1, 100), ct))
            .Select(entry => new AuditEntryResponse(
                entry.Id,
                entry.FileId,
                entry.ActorId,
                entry.Action,
                entry.Outcome,
                entry.IpAddress,
                entry.CorrelationId,
                entry.Details,
                entry.OccurredAtUtc
            ))
            .ToArray();
}
