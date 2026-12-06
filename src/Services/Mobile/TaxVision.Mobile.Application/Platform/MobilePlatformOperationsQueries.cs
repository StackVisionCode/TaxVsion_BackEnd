using BuildingBlocks.Common;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Application.Platform;

// V2-F8-L12: lecturas de plataforma, solo metadatos. Sin coordenadas, sin cliente, sin fotos ni ids de archivo.

public sealed record ListStaffMileageAccessQuery(
    Guid? TenantId,
    string? Action,
    DateTime? FromUtc,
    DateTime? ToUtc,
    int Page = 1,
    int PageSize = 20
);

/// <summary>Quién del personal abrió el trazado o exportó, en qué oficina y cuándo.</summary>
public sealed record StaffMileageAccessAdminItem(
    Guid Id,
    Guid TenantId,
    Guid StaffUserId,
    Guid? TripId,
    string Action,
    DateTime OccurredAtUtc
);

public sealed record GetVehiclePhotoSweepStatusQuery;

public sealed record VehiclePhotoFailureCount(string Code, int Count);

/// <summary>Estado del barrido de fotos pendientes (todas las oficinas).</summary>
public sealed record VehiclePhotoSweepStatusResponse(
    int Pending,
    int UnderReview,
    int Overdue,
    DateTime? OldestPendingRequestedAtUtc,
    IReadOnlyList<VehiclePhotoFailureCount> LastFailures,
    int TimeoutMinutes
);

/// <summary>Lecturas que cruzan oficinas a propósito (solo PlatformAdmin).</summary>
public interface IMobilePlatformOperationsReader
{
    Task<PagedResult<StaffMileageAccessAdminItem>> ListStaffMileageAccessAsync(
        ListStaffMileageAccessQuery query,
        int page,
        int size,
        CancellationToken ct
    );

    Task<VehiclePhotoSweepStatusResponse> GetVehiclePhotoSweepStatusAsync(CancellationToken ct);
}

public static class MobilePlatformPaging
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;

    public static (int Page, int Size) Normalize(int page, int size) =>
        (Math.Clamp(page, 1, 10_000), size < 1 ? DefaultPageSize : Math.Min(size, MaxPageSize));
}

public static class ListStaffMileageAccessHandler
{
    public static async Task<Result<PagedResult<StaffMileageAccessAdminItem>>> Handle(
        ListStaffMileageAccessQuery query,
        IMobilePlatformOperationsReader reader,
        CancellationToken ct
    )
    {
        if (query.FromUtc is { } from && query.ToUtc is { } to && from >= to)
            return Result.Failure<PagedResult<StaffMileageAccessAdminItem>>(
                new Error("StaffMileageAccess.InvalidRange", "The start must be before the end.")
            );
        var (page, size) = MobilePlatformPaging.Normalize(query.Page, query.PageSize);
        return Result.Success(await reader.ListStaffMileageAccessAsync(query, page, size, ct));
    }
}

public static class GetVehiclePhotoSweepStatusHandler
{
    public static Task<VehiclePhotoSweepStatusResponse> Handle(
        GetVehiclePhotoSweepStatusQuery _,
        IMobilePlatformOperationsReader reader,
        CancellationToken ct
    ) => reader.GetVehiclePhotoSweepStatusAsync(ct);
}
