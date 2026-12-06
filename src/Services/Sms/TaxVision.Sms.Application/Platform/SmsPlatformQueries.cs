namespace TaxVision.Sms.Application.Platform;

/// <summary>V2-F8-L08: lectura cross-tenant de la consola de plataforma. Solo conteos.</summary>
public interface ISmsPlatformReadService
{
    Task<SmsPlatformSummary> GetPlatformSummaryAsync(DateTime fromUtc, DateTime toUtc, int top, CancellationToken ct);

    Task<TenantSmsSummary> GetTenantSummaryAsync(Guid tenantId, DateTime fromUtc, DateTime toUtc, CancellationToken ct);
}

/// <summary>Ventana en días hacia atrás desde ahora (1..365) y tope de oficinas (1..200).</summary>
public sealed record GetSmsPlatformSummaryQuery(int SinceDays = 30, int Top = 50);

public sealed record GetTenantSmsSummaryQuery(Guid TenantId, int SinceDays = 30);

internal static class SmsPlatformWindow
{
    public static (DateTime From, DateTime To) Of(TimeProvider clock, int sinceDays)
    {
        var to = clock.GetUtcNow().UtcDateTime;
        return (to.AddDays(-Math.Clamp(sinceDays, 1, 365)), to);
    }
}

public static class GetSmsPlatformSummaryHandler
{
    public static Task<SmsPlatformSummary> Handle(
        GetSmsPlatformSummaryQuery query,
        ISmsPlatformReadService reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var (from, to) = SmsPlatformWindow.Of(clock, query.SinceDays);
        return reader.GetPlatformSummaryAsync(from, to, Math.Clamp(query.Top, 1, 200), ct);
    }
}

public static class GetTenantSmsSummaryHandler
{
    public static Task<TenantSmsSummary> Handle(
        GetTenantSmsSummaryQuery query,
        ISmsPlatformReadService reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var (from, to) = SmsPlatformWindow.Of(clock, query.SinceDays);
        return reader.GetTenantSummaryAsync(query.TenantId, from, to, ct);
    }
}
