namespace TaxVision.Auth.Application.Abstractions;

/// <summary>F3-03 (SP-26): los navegadores con que la cuenta ya inició sesión (sesiones vigentes y cerradas).</summary>
public interface ISessionDeviceHistory
{
    Task<IReadOnlyList<string?>> GetUserAgentsAsync(Guid userId, CancellationToken ct);
}
