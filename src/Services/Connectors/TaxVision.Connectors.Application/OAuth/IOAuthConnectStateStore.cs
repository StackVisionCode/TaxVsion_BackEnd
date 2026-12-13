using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.OAuth;

/// <summary>Datos del intento de conectar cuenta que originó un <c>state</c> — recuperados en el callback via <see cref="IOAuthConnectStateStore.ConsumeAsync"/>.</summary>
public sealed record OAuthConnectState(
    Guid TenantId,
    ProviderCode ProviderCode,
    Guid InitiatedByUserId,
    // Email del usuario en el sistema al iniciar el flujo — se compara en el callback contra el
    // email que devuelve el proveedor (política estricta: el buzón debe ser el del propio usuario).
    string? InitiatorEmail = null,
    // Origen (scheme+host) del frontend que inició el flujo — el callback redirige el navegador de
    // vuelta AHÍ (el subdominio del tenant donde el usuario está logueado), no a un BaseUrl fijo.
    // Se valida contra el dominio permitido antes de usarse (nunca open redirect).
    string? ReturnOrigin = null,
    // true = conectar el buzón de OFICINA (compartido, sin restricción de identidad); false = buzón
    // PERSONAL del usuario (el email autorizado debe coincidir con su login). Default false.
    bool AsOffice = false,
    // true = lo inició un PlatformAdmin (sin proyección en el tenant; el callback no valida que siga activo).
    bool InitiatorIsPlatformAdmin = false,
    // CN-10: verificador PKCE; null en un intento iniciado antes de tenerlo.
    string? CodeVerifier = null,
    // App con la que se pidió el permiso: el código solo se canjea con ella. null = intento anterior a guardarla.
    string? ClientId = null
);

/// <summary>
/// CSRF + single-use para el flujo de conectar cuenta (D3 §12.3): el <c>state</c> es un token opaco
/// (nunca autocontenido — un state falsificado simplemente no matchea nada acá y el callback lo
/// rechaza). TTL 10 minutos, consumido exactamente una vez.
/// </summary>
public interface IOAuthConnectStateStore
{
    Task<string> CreateAsync(
        Guid tenantId,
        ProviderCode providerCode,
        Guid initiatedByUserId,
        string? initiatorEmail = null,
        string? returnOrigin = null,
        bool asOffice = false,
        bool initiatorIsPlatformAdmin = false,
        string? codeVerifier = null,
        string? clientId = null,
        CancellationToken ct = default
    );

    /// <summary>Devuelve el estado y lo borra atómicamente — un mismo <paramref name="state"/> nunca puede consumirse dos veces. Null si no existe, expiró, o ya fue consumido.</summary>
    Task<OAuthConnectState?> ConsumeAsync(string state, CancellationToken ct = default);
}
