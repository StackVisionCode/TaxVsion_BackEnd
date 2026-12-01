using TaxVision.Connectors.Application.Messages;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Tope diario de automáticos por buzón vigente (tarjeta «Sending» del CRM).</summary>
public sealed record GetAutomatedSendingCapQuery;

public static class GetAutomatedSendingCapHandler
{
    public static Task<int> Handle(
        GetAutomatedSendingCapQuery query,
        IAutomatedSendCapReader cap,
        CancellationToken ct
    ) => cap.GetDailyCapAsync(ct);
}
