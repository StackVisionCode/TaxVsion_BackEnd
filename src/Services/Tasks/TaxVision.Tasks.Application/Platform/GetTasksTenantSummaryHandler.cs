namespace TaxVision.Tasks.Application.Platform;

public static class GetTasksTenantSummaryHandler
{
    public static Task<TasksTenantSummaryResponse> Handle(
        GetTasksTenantSummaryQuery query,
        ITasksPlatformReadService reader,
        CancellationToken ct
    ) => reader.GetTenantSummaryAsync(query.TenantId, ct);
}
