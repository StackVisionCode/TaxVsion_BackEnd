using TaxVision.Campaigns.Application.ChannelControl.Abstractions;

namespace TaxVision.Campaigns.Application.ChannelControl.Queries;

/// <summary>V2-F8-L08 (C H-15): canales Push o In-App restringidos hoy en todas las oficinas.</summary>
public sealed record ListActiveChannelBlocksQuery;

/// <summary>Una restricción vigente. Sin la nota libre: el detalle por oficina la muestra.</summary>
public sealed record ActiveChannelBlockItem(
    Guid TenantId,
    string Channel,
    string State,
    string? ReasonCode,
    DateTime? BlockedUntilUtc,
    string SetBy,
    DateTime SetAtUtc
);

public static class ListActiveChannelBlocksHandler
{
    public static async Task<IReadOnlyList<ActiveChannelBlockItem>> Handle(
        ListActiveChannelBlocksQuery query,
        ICampaignChannelControlRepository controls,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var restricted = await controls.ListRestrictedAsync(ct);

        // Una temporal vencida ya no rige: queda fuera.
        return restricted
            .Where(control => control.BlocksNewRuns(nowUtc))
            .OrderByDescending(control => control.SetAtUtc)
            .ThenBy(control => control.TenantId)
            .Select(control => new ActiveChannelBlockItem(
                control.TenantId,
                control.Channel.ToString(),
                control.EffectiveState(nowUtc).ToString(),
                control.ReasonCode,
                control.BlockedUntilUtc,
                control.SetBy,
                control.SetAtUtc
            ))
            .ToList();
    }
}
