using TaxVision.Notification.Domain.Pushing;

namespace TaxVision.Notification.Application.Push.Apple;

public interface IAppleCallPushAccountRepository
{
    Task<AppleCallPushAccount?> GetAsync(CancellationToken ct);

    Task AddAsync(AppleCallPushAccount account, CancellationToken ct);
}

/// <summary>Clave descifrada, solo en memoria.</summary>
public sealed record AppleCallPushCredentials(
    bool Enabled,
    string KeyId,
    string TeamId,
    string BundleId,
    bool UseSandbox,
    string PrivateKey
)
{
    /// <summary>Canal de llamadas de la app.</summary>
    public string Topic => $"{BundleId}.voip";

    public Uri Host => new(UseSandbox ? "https://api.sandbox.push.apple.com" : "https://api.push.apple.com");

    public override string ToString() => $"AppleCallPushCredentials {{ KeyId = {KeyId} }}";
}

/// <summary>Lo guardado en la consola, en memoria 30 s. Null = sin configurar o la clave no se descifra.</summary>
public interface IAppleCallPushSettings
{
    Task<AppleCallPushCredentials?> CurrentAsync(CancellationToken ct);

    /// <summary>Olvida lo leído tras guardar. Las demás réplicas lo ven en 30 s.</summary>
    void Invalidate();
}

/// <summary>Datos de la app que se proponen antes de configurar por primera vez.</summary>
public sealed class AppleCallPushDefaults
{
    public const string SectionName = "Notification:Push:ApnsVoip";

    public string TeamId { get; set; } = string.Empty;
    public string BundleId { get; set; } = string.Empty;
}

public enum AppleCallPushOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,
    NotConfigured = 4,
}

/// <summary>Resultado sin datos de Apple: qué pasó y, si se rechazó, qué revisar.</summary>
public sealed record AppleCallPushCheck(AppleCallPushOutcome Outcome, string? RejectedField = null);

/// <summary>Pregunta a Apple si acepta la clave. No hace sonar ningún teléfono.</summary>
public interface IAppleCallPushTester
{
    Task<AppleCallPushCheck> TestAsync(AppleCallPushCredentials credentials, CancellationToken ct);
}
