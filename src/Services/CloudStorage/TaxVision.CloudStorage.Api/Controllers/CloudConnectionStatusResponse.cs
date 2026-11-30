using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// <c>GET /storage/providers/{provider}</c>. Responde siempre, con derecho o sin él. Aditivos: <c>needsReview</c>
/// (ligada a alguien que se retiró) y los de External Drive: <c>entitled</c>, <c>state</c> (Active, Suspended,
/// Revoked o null), <c>stateReason</c>, <c>graceEndsAtUtc</c> y <c>revokedAtUtc</c>.
/// </summary>
public sealed record CloudConnectionStatusResponse(
    bool Connected,
    string? Email,
    bool NeedsReview,
    string? ReviewReason,
    DateTime? ReviewRequiredAtUtc,
    bool Entitled,
    string? State,
    string? StateReason,
    DateTime? GraceEndsAtUtc,
    DateTime? RevokedAtUtc
)
{
    public static CloudConnectionStatusResponse From(CloudConnectionStatus status) =>
        new(
            status.Connected,
            status.Email,
            status.NeedsReview,
            status.ReviewReason,
            status.ReviewRequiredAtUtc,
            status.Entitled,
            status.State,
            status.StateReason,
            status.GraceEndsAtUtc,
            status.RevokedAtUtc
        );
}
