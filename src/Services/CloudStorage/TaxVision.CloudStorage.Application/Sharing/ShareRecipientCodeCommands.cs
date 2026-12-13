using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Sharing;

/// <summary>SP-06: el destinatario externo pide el código que llega a su correo.</summary>
public sealed record RequestShareRecipientCodeCommand(string Token, string? Email, string? Language);

/// <summary>SP-06: el destinatario externo pone el código y recibe un pase temporal para abrir el enlace.</summary>
public sealed record VerifyShareRecipientCodeCommand(string Token, string? Email, string? Code);

public sealed record ShareRecipientGrantResponse(string Grant, DateTime ExpiresAtUtc);

public static class RequestShareRecipientCodeHandler
{
    // Siempre termina igual hacia afuera: no revela si el enlace o el correo existen.
    public static async Task Handle(
        RequestShareRecipientCodeCommand command,
        IShareLinkRepository shares,
        IStorageLimitRepository limits,
        IProtectedPayloadCodec codec,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ILogger<RequestShareRecipientCodeCommand> logger,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.Token) || string.IsNullOrWhiteSpace(command.Email))
            return;
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(command.Token), ct);
        if (link is null || await PublicShareOfficeAccess.IsBlockedAsync(link, limits, ct))
            return;

        var email = command.Email.Trim().ToLowerInvariant();
        var code = ShareRecipientSecret.NewCode();
        var challengeId = Guid.NewGuid();
        ProtectedPayload payload;
        try
        {
            payload = codec.Protect(
                ShareRecipientCodeSchemas.Code,
                ShareRecipientCodeSchemas.Binding(link.TenantId, challengeId),
                new ShareRecipientCodePayload(email, code, LanguageOf(command.Language))
            );
        }
        catch (Exception ex)
            when (ex
                    is InvalidOperationException
                        or ArgumentException
                        or System.Security.Cryptography.CryptographicException
            )
        {
            // Sin clave no se manda el código en claro: falla cerrado y no se guarda nada.
            logger.LogWarning(
                "Share recipient code not sent for share {ShareLinkId}: encryption unavailable.",
                link.Id
            );
            return;
        }

        var issued = link.IssueRecipientCode(email, ShareRecipientSecret.HashCode(link.Id, email, code), now);
        if (issued.IsFailure)
            return;
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new ShareRecipientCodeRequestedIntegrationEvent
            {
                EventId = challengeId,
                TenantId = link.TenantId,
                CorrelationId = link.Id.ToString(),
                ShareLinkId = link.Id,
                ChallengeId = challengeId,
                ExpiresAtUtc = now.Add(ShareRecipientSecret.CodeLifetime),
                Payload = payload,
            }
        );
    }

    private static string LanguageOf(string? language) =>
        string.Equals(language?.Trim(), "es", StringComparison.OrdinalIgnoreCase) ? "Es" : "En";
}

public static class VerifyShareRecipientCodeHandler
{
    public static async Task<Result<ShareRecipientGrantResponse>> Handle(
        VerifyShareRecipientCodeCommand command,
        IShareLinkRepository shares,
        IStorageLimitRepository limits,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (
            string.IsNullOrWhiteSpace(command.Token)
            || string.IsNullOrWhiteSpace(command.Email)
            || string.IsNullOrWhiteSpace(command.Code)
        )
            return Result.Failure<ShareRecipientGrantResponse>(ShareErrors.RecipientCodeInvalid);
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(command.Token), ct);
        if (link is null || await PublicShareOfficeAccess.IsBlockedAsync(link, limits, ct))
            return Result.Failure<ShareRecipientGrantResponse>(ShareErrors.RecipientCodeInvalid);

        var grant = ShareRecipientSecret.NewGrant();
        var verified = link.VerifyRecipientCode(
            command.Email,
            ShareRecipientSecret.HashCode(link.Id, command.Email, command.Code),
            ShareRecipientSecret.HashGrant(grant),
            now
        );
        // Los intentos fallidos también se guardan: el contador frena la fuerza bruta.
        await unitOfWork.SaveChangesAsync(ct);
        if (verified.IsFailure)
            return Result.Failure<ShareRecipientGrantResponse>(verified.Error);
        var expiresAt = now.Add(ShareRecipientSecret.GrantLifetime);
        return Result.Success(
            new ShareRecipientGrantResponse(grant, expiresAt < link.ExpiresAtUtc ? expiresAt : link.ExpiresAtUtc)
        );
    }
}
