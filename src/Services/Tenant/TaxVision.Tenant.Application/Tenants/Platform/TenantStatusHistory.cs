using BuildingBlocks.Results;

namespace TaxVision.Tenant.Application.Tenants.Platform;

/// <summary>Una fila del historial de estados para la consola (V2-F5-L01).</summary>
public sealed record TenantStatusChangeResponse(
    Guid Id,
    string FromStatus,
    string ToStatus,
    string? Reason,
    string? ReasonCode,
    string? TicketId,
    Guid? ChangedByUserId,
    DateTime ChangedAtUtc,
    long TenantVersion
);

/// <summary>Historial de estados de una oficina, del más reciente al más viejo.</summary>
public sealed record GetTenantStatusHistoryQuery(Guid TenantId);

public static class GetTenantStatusHistoryHandler
{
    public const int MaxEntries = 100;

    public static async Task<Result<IReadOnlyList<TenantStatusChangeResponse>>> Handle(
        GetTenantStatusHistoryQuery query,
        IPlatformTenantReader reader,
        CancellationToken ct
    )
    {
        var history = await reader.GetStatusHistoryAsync(query.TenantId, MaxEntries, ct);
        return history is null
            ? Result.Failure<IReadOnlyList<TenantStatusChangeResponse>>(PlatformTenantErrors.NotFound)
            : Result.Success(history);
    }
}

public static class PlatformTenantErrors
{
    // Inexistente y oficina de plataforma responden igual.
    public static readonly Error NotFound = new("Tenant.NotFound", "Tenant does not exist.");
}
