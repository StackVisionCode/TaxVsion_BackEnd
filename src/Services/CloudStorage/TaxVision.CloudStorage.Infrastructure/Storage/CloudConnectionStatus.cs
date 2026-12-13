using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Estado de la conexión de un proveedor de nube de la oficina, tal cual lo lee el CRM. <c>Connected</c> = guarda
/// credencial (Active, Suspended o Paused). <c>State</c> null = nunca conectó (o se desconectó).
/// </summary>
public sealed record CloudConnectionStatus(
    bool Connected,
    string? Email,
    bool NeedsReview,
    string? ReviewReason,
    DateTime? ReviewRequiredAtUtc,
    bool Entitled = true,
    string? State = null,
    string? StateReason = null,
    DateTime? GraceEndsAtUtc = null,
    DateTime? RevokedAtUtc = null,
    bool RequiresReconnect = false,
    bool CanResume = false
)
{
    public static CloudConnectionStatus From(TenantCloudConnection? connection, bool entitled = true) =>
        connection is null
            ? new(false, null, false, null, null, entitled)
            : new(
                connection.HoldsToken,
                connection.AccountEmail,
                connection.NeedsReview,
                connection.ReviewReason,
                connection.ReviewRequiredAtUtc,
                entitled,
                connection.State.ToString(),
                connection.StateReason?.ToString(),
                connection.GraceEndsAtUtc,
                connection.RevokedAtUtc,
                connection.RequiresReconnect,
                connection.CanResume
            );
}
