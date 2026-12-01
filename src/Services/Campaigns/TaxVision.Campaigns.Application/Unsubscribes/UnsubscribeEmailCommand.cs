using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>Baja pública por token (MAIL-02): el botón del cliente de correo o la página de la oficina.</summary>
public sealed record UnsubscribeEmailCommand(string Token, EmailUnsubscribeSource Source);

/// <summary>Idempotente: una segunda baja no cambia nada. Un token desconocido es <c>EmailUnsubscribe.NotFound</c>.</summary>
public static class UnsubscribeEmailHandler
{
    public static async Task<Result> Handle(
        UnsubscribeEmailCommand command,
        IEmailUnsubscribeRepository unsubscribes,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var row = await FindAsync(command.Token, unsubscribes, ct);
        if (row is null)
            return Result.Failure(EmailUnsubscribeErrors.NotFound);

        if (row.Unsubscribe(clock.GetUtcNow().UtcDateTime, command.Source))
            await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    internal static Task<EmailUnsubscribe?> FindAsync(
        string? token,
        IEmailUnsubscribeRepository unsubscribes,
        CancellationToken ct
    ) =>
        string.IsNullOrWhiteSpace(token) || token.Length > EmailUnsubscribe.MaxTokenLength
            ? Task.FromResult<EmailUnsubscribe?>(null)
            : unsubscribes.FindByTokenAsync(token.Trim(), ct);
}
