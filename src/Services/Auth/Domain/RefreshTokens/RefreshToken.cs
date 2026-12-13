using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.RefreshTokens;

public sealed class RefreshToken : TenantEntity
{
    private const string RotatedReason = "rotated";

    private RefreshToken() { }

    [UserReference(
        UserReferenceKind.Credential,
        HandledBy = "OffboardUserHandler",
        Note = "Se revocan al instante (SessionAccessCutoff)."
    )]
    public Guid UserId { get; private set; }

    /// <summary>Sesión (familia de rotación) a la que pertenece el token. Null solo para tokens heredados pre-sesiones, que se consideran inválidos.</summary>
    public Guid? SessionId { get; private set; }

    /// <summary>Cadena de la sesión a la que pertenece. La rotación la hereda.</summary>
    public SessionSurface Surface { get; private set; }

    public string TokenHash { get; private set; } = default!;
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }
    public string? RevokedReason { get; private set; }

    public bool IsActive => RevokedAtUtc is null && ExpiresAtUtc > DateTime.UtcNow;
    public bool WasRotated => ReplacedByTokenId is not null;

    /// <summary>
    /// Margen tras rotar: recargar la página o tener dos pestañas manda el mismo token dos veces casi a la vez.
    /// </summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(10);

    /// <summary>Se rotó hace un instante (no se revocó por otra razón).</summary>
    public bool WasJustRotated(DateTime nowUtc) =>
        WasRotated && RevokedReason == RotatedReason && RevokedAtUtc >= nowUtc - RepeatWindow;

    public static RefreshToken Create(
        Guid tenantId,
        Guid userId,
        Guid sessionId,
        string tokenHash,
        DateTime expiresAtUtc,
        SessionSurface surface = SessionSurface.Workspace
    )
    {
        var token = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SessionId = sessionId,
            Surface = surface,
            TokenHash = tokenHash,
            ExpiresAtUtc = expiresAtUtc,
            CreatedAtUtc = DateTime.UtcNow,
        };
        token.SetTenant(tenantId);
        return token;
    }

    public void Rotate(Guid replacementTokenId)
    {
        RevokedAtUtc ??= DateTime.UtcNow;
        ReplacedByTokenId = replacementTokenId;
        RevokedReason ??= RotatedReason;
    }

    public void Revoke(string reason)
    {
        RevokedAtUtc ??= DateTime.UtcNow;
        RevokedReason ??= reason;
    }
}
