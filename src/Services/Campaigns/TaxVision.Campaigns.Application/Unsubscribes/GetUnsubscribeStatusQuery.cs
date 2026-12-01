using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>Estado de un enlace de baja para la página pública de la oficina. No devuelve el correo ni la oficina.</summary>
public sealed record GetUnsubscribeStatusQuery(string Token);

public sealed record UnsubscribeStatusResponse(bool Unsubscribed);

public static class GetUnsubscribeStatusHandler
{
    public static async Task<Result<UnsubscribeStatusResponse>> Handle(
        GetUnsubscribeStatusQuery query,
        IEmailUnsubscribeRepository unsubscribes,
        CancellationToken ct
    )
    {
        var row = await UnsubscribeEmailHandler.FindAsync(query.Token, unsubscribes, ct);
        return row is null
            ? Result.Failure<UnsubscribeStatusResponse>(EmailUnsubscribeErrors.NotFound)
            : Result.Success(new UnsubscribeStatusResponse(row.IsUnsubscribed));
    }
}
