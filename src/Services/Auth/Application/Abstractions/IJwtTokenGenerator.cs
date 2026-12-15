using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Abstractions;

public sealed record AccessToken(string Token, int ExpiresInSeconds);

public interface IJwtTokenGenerator
{
    /// <summary>
    /// Emite un access token JWT con claims: sub, email, tenant_id, actor_type,
    /// customer_id, zoneinfo, sid, jti, amr, roles, perm_v e is_owner cuando aplica. No lleva permisos embebidos
    /// (RBAC Fase 7.5.10) — el resolver de permisos consulta la proyección local de
    /// cada servicio via IUserPermissionsSource, usando perm_v para detectar staleness.
    /// <para>El Account del Landing lleva <c>surface=account</c> y su propia audiencia; <paramref name="reauthenticatedAtUtc"/>
    /// agrega <c>reauth_at</c> (step-up) solo al token que emite la reautenticación.</para>
    /// <para><paramref name="blockedOffice"/> limita el token del TenantAdmin de una oficina bloqueada por no pagar (el
    /// Gateway solo le deja pagar, pedir la exportación y salir). CP-03: <paramref name="blockedOfficeExport"/> le abre
    /// las descargas cuando TaxOffix las liberó; <paramref name="exportReleased"/>, lo mismo en la oficina cerrada.</para>
    /// </summary>
    AccessToken Generate(
        User user,
        string effectiveTimeZoneId,
        Guid sessionId,
        IReadOnlyCollection<string> roles,
        IReadOnlyCollection<string> authMethods,
        SessionSurface surface = SessionSurface.Workspace,
        DateTime? reauthenticatedAtUtc = null,
        bool mfaEnrollmentOnly = false,
        bool passwordChangeOnly = false,
        bool operatorAttestationOnly = false,
        bool tenantExportOnly = false,
        bool blockedOfficeExport = false,
        bool blockedOffice = false,
        bool exportReleased = false
    );

    /// <summary>
    /// Emite un token de SERVICIO (client-credentials / M2M) para un tenant concreto, con
    /// <c>actor_type=Service</c> y los permisos indicados. No lleva usuario/sesión. Uso: workers de
    /// otros servicios que llaman a APIs internas (p. ej. Notification → CloudStorage) sin request de usuario.
    /// </summary>
    AccessToken GenerateServiceToken(
        Guid tenantId,
        string clientId,
        IReadOnlyCollection<string> permissions,
        int lifetimeMinutes
    );

    /// <summary>
    /// Variante M2M con audience y scopes explícitos.
    /// </summary>
    AccessToken GenerateScopedServiceToken(
        Guid tenantId,
        string clientId,
        IReadOnlyCollection<string> permissions,
        IReadOnlyCollection<string> scopes,
        string audience,
        int lifetimeMinutes
    );

    /// <summary>
    /// Emite un ticket de un solo propósito: prueba criptográfica de que <paramref name="email"/>
    /// reservó <paramref name="slug"/> en Auth (ver ReserveSubdomainHandler). TaxVision.Tenant.Api
    /// lo valida localmente vía su policy de autorización (claim "purpose"), sin llamar de vuelta
    /// a Auth por HTTP. No lleva usuario/sesión — es una capability, no una identidad.
    /// </summary>
    AccessToken GenerateTenantRegistrationTicket(string slug, string email, DateTime expiresAtUtc);
}

/// <summary>Expone el JSON Web Key Set público cuando se firma con RS256.</summary>
public interface IJwksProvider
{
    /// <summary>JWKS serializado, o "{"keys":[]}" cuando se firma con clave simétrica.</summary>
    string GetJwksJson();
}
