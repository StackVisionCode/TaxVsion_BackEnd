using BuildingBlocks.Messaging.TenantIntegrationEvents;

namespace TaxVision.Tenant.Application.Purge;

/// <summary>
/// V2-F5-L10: un paso del job para una corrida. Si toca, anota el intento y devuelve la misma solicitud con un intento
/// más (los participantes son idempotentes y los que ya acusaron vuelven a acusar sin efecto); si se agotaron, la deja
/// estancada y no publica. La unidad del job confirma la corrida y el aviso juntos.
/// </summary>
public static class TenantPurgeRetries
{
    public static async Task<TenantPurgeRequestedIntegrationEvent?> RetryIfDueAsync(
        Guid runId,
        DateTime nowUtc,
        TenantPurgeOptions options,
        string correlationId,
        ITenantPurgeRunRepository runs,
        CancellationToken ct = default
    )
    {
        var run = await runs.GetByIdAsync(runId, ct);
        if (run is null || !run.IsRetryDue(nowUtc, options.RetryAfter))
            return null;

        var retry = run.RegisterRetry(nowUtc, options.RetryAfter, options.MaxAttempts);
        if (retry.IsFailure || !retry.Value)
            return null;

        return TenantPurgeRequests.For(run, correlationId);
    }
}

internal static class TenantPurgeRequests
{
    public static TenantPurgeRequestedIntegrationEvent For(Domain.Purge.TenantPurgeRun run, string correlationId) =>
        new()
        {
            TenantId = run.TenantId,
            CorrelationId = correlationId,
            PurgedTenantId = run.TenantId,
            PurgeRunId = run.Id,
            Attempt = run.Attempts,
            ClosedAtUtc = run.ClosedAtUtc,
            RequestedAtUtc = run.LastRequestedAtUtc,
        };
}
