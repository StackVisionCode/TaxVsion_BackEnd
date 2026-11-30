using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>PlatformAdmin: modo vigente del tope de buzones.</summary>
public sealed record GetMailboxQuotaPolicyQuery;

public static class GetMailboxQuotaPolicyHandler
{
    public static async Task<MailboxQuotaPolicyResponse> Handle(
        GetMailboxQuotaPolicyQuery query,
        IMailboxQuotaPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return MailboxQuotaPolicyResponse.From(
            stored ?? MailboxQuotaPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

/// <summary>PlatformAdmin: últimos cambios de la política (tope 200).</summary>
public sealed record ListMailboxQuotaPolicyChangesQuery(int Take);

public static class ListMailboxQuotaPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<MailboxQuotaPolicyChangeItem>> Handle(
        ListMailboxQuotaPolicyChangesQuery query,
        IMailboxQuotaPolicyRepository policies,
        CancellationToken ct
    )
    {
        var changes = await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct);
        return changes
            .Select(c => new MailboxQuotaPolicyChangeItem(c.Setting, c.Before, c.After, c.Reason, c.ChangedBy, c.AtUtc))
            .ToList();
    }
}
