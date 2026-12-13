using BuildingBlocks.Persistence;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Sharing;

/// <summary>Cambia la contraseña de un enlace público (archivo o carpeta) por un pase temporal.</summary>
public sealed record UnlockPublicShareCommand(
    string Token,
    string? Password,
    string? RecipientEmail,
    string? RecipientGrant,
    string? Ip,
    string? UserAgent
);

public enum ShareUnlockOutcome
{
    Unlocked,
    WrongPassword,

    /// <summary>Demasiadas contraseñas fallidas: el enlace no acepta intentos por un rato.</summary>
    PasswordLocked,
    NotFound,
}

public sealed record ShareUnlockResult(ShareUnlockOutcome Outcome, string? Pass = null, DateTime? ExpiresAtUtc = null);

public static class UnlockPublicShareHandler
{
    public static async Task<ShareUnlockResult> Handle(
        UnlockPublicShareCommand command,
        IShareLinkRepository shares,
        IShareLinkPasswordHasher passwordHasher,
        IStorageLimitRepository limits,
        IStoragePlatformSettingsProvider platform,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var now = clock.UtcNow;
        var link = await shares.GetByTokenHashAsync(ShareToken.HashOf(command.Token), ct);
        if (
            link is null
            || !link.IsUsable(now)
            || !IsServedByPublicEndpoint(link, command, now)
            || await PublicShareOfficeAccess.IsBlockedAsync(link, limits, ct)
        )
            return new ShareUnlockResult(ShareUnlockOutcome.NotFound);

        var outcome = await SharePasswordGuard.CheckAsync(
            link,
            command.Password,
            passwordHasher,
            limits,
            platform,
            now,
            ct
        );
        switch (outcome)
        {
            case SharePasswordOutcome.NotRequired:
                return new ShareUnlockResult(ShareUnlockOutcome.NotFound);
            case SharePasswordOutcome.Missing:
                return new ShareUnlockResult(ShareUnlockOutcome.WrongPassword);
            case SharePasswordOutcome.Accepted:
                // El guardia puso a cero los intentos fallidos.
                await unitOfWork.SaveChangesAsync(ct);
                var pass = SharePasswordPass.Issue(link, now)!.Value;
                return new ShareUnlockResult(ShareUnlockOutcome.Unlocked, pass.Value, pass.ExpiresAtUtc);
        }

        var locked = outcome == SharePasswordOutcome.Locked;
        audit.Add(
            StorageAccessLog.Create(
                link.TenantId,
                null,
                link.CreatedByUserId,
                "share.access-denied",
                "forbidden",
                command.Ip,
                command.UserAgent,
                link.Id.ToString(),
                "channel=public",
                now
            )
        );
        // Los intentos fallidos también se guardan: el contador frena la fuerza bruta.
        await unitOfWork.SaveChangesAsync(ct);
        await ShareLinkResolutionSignals.PublishAccessDeniedAsync(
            bus,
            link,
            "public",
            locked ? "PasswordLocked" : "WrongPassword",
            ct
        );
        return new ShareUnlockResult(locked ? ShareUnlockOutcome.PasswordLocked : ShareUnlockOutcome.WrongPassword);
    }

    private static bool IsServedByPublicEndpoint(ShareLink link, UnlockPublicShareCommand command, DateTime now) =>
        link.Visibility switch
        {
            ShareVisibility.Public or ShareVisibility.ExternalLink => true,
            ShareVisibility.ExternalRecipients => link.RecipientHasAccess(
                command.RecipientEmail,
                command.RecipientGrant,
                now
            ),
            _ => false,
        };
}
