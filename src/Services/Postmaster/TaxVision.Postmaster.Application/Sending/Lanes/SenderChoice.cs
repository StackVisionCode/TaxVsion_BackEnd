using BuildingBlocks.Results;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Application.Sending.Lanes;

/// <summary>La política del pedido y la decisión de carril que se tomó con ella; viaja a los dos carriles.</summary>
internal sealed record SenderChoice(SenderPolicy Policy, SenderDecision Decision)
{
    /// <summary>Deja la política y el motivo en el mensaje recién encolado.</summary>
    public Result<SentMessage> Stamp(Result<SentMessage> queued)
    {
        if (queued.IsSuccess)
            queued.Value.RecordSenderDecision(Policy, Decision.Reason);
        return queued;
    }
}
