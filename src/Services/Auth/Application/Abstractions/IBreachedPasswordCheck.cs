namespace TaxVision.Auth.Application.Abstractions;

/// <summary>
/// F3-03 (SP-26): ¿la contraseña aparece en filtraciones públicas? Si el servicio no responde, contesta que no:
/// nunca bloquea a quien elige una contraseña.
/// </summary>
public interface IBreachedPasswordCheck
{
    Task<bool> IsBreachedAsync(string password, CancellationToken ct);
}
