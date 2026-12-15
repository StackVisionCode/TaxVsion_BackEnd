using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string? Secret { get; set; }
    public string Issuer { get; set; } = default!;
    public string Audience { get; set; } = default!;

    /// <summary>Audiencia de los tokens del Account del Landing. Solo la aceptan los servicios que el Account usa.</summary>
    public string AccountAudience { get; set; } = "TaxVision.Account";
    public int AccessMinutes { get; set; } = 15;

    /// <summary>Vida del token solo-MFA (minutos): corta, alcanza para configurar el segundo factor.</summary>
    public int MfaEnrollmentAccessMinutes { get; set; } = 10;

    /// <summary>Vida del token de cambio obligatorio (minutos): alcanza para elegir la contraseña nueva.</summary>
    public int PasswordChangeAccessMinutes { get; set; } = 10;

    /// <summary>Vida del token «solo aviso» del operador (minutos): alcanza para leer y firmar el aviso.</summary>
    public int OperatorAttestationAccessMinutes { get; set; } = 10;

    /// <summary>Clave privada RSA en PEM (activa RS256). Preferir PrivateKeyPath con un secret montado.</summary>
    public string? PrivateKeyPem { get; set; }

    /// <summary>Ruta a un archivo PEM con la clave privada RSA (activa RS256).</summary>
    public string? PrivateKeyPath { get; set; }
}

public sealed class JwtTokenGenerator(IOptions<JwtOptions> options, SigningKeyProvider signingKeys) : IJwtTokenGenerator
{
    private readonly JwtOptions _options = options.Value;

    public AccessToken Generate(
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
    )
    {
        // Una sola marca: contraseña, luego MFA, luego el aviso del operador y al final solo exportación.
        operatorAttestationOnly = operatorAttestationOnly && !passwordChangeOnly && !mfaEnrollmentOnly;
        tenantExportOnly = tenantExportOnly && !passwordChangeOnly && !mfaEnrollmentOnly && !operatorAttestationOnly;
        // CP-03: la marca de oficina bloqueada va solo en una sesión normal.
        blockedOfficeExport =
            blockedOfficeExport
            && !passwordChangeOnly
            && !mfaEnrollmentOnly
            && !operatorAttestationOnly
            && !tenantExportOnly;
        // Oficina bloqueada por no pagar: tampoco se mezcla con las otras marcas.
        blockedOffice =
            blockedOffice && !passwordChangeOnly && !mfaEnrollmentOnly && !operatorAttestationOnly && !tenantExportOnly;
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("sid", sessionId.ToString()),
            new(ClaimNames.TenantId, user.TenantId.ToString()),
            new(ClaimNames.ActorType, user.ActorType.ToString()),
            new("zoneinfo", effectiveTimeZoneId),
            new("perm_v", user.PermissionsVersion.ToString()),
        };

        // Inv. 05 (APP-006): la aplicación la deriva el servidor de la superficie y del actor; channel y surface siguen.
        claims.Add(
            new Claim(
                ClientApplicationClaim.Type,
                ClientApplicationCodes.Code(ClientApplicationResolver.Resolve(surface, user.ActorType))
            )
        );

        if (user.CustomerId is Guid customerId)
            claims.Add(new Claim(ClaimNames.CustomerId, customerId.ToString()));

        if (user.IsOwner)
            claims.Add(new Claim(ClaimNames.IsOwner, "true"));

        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(authMethods.Select(method => new Claim(JwtRegisteredClaimNames.Amr, method)));

        if (surface == SessionSurface.Account)
            claims.Add(new Claim(ClaimNames.Surface, AccessSurface.Account));

        // Solo informa la superficie de la sesión (el Gateway deja las rutas de plataforma a la consola); no cierra endpoints.
        claims.Add(new Claim(SessionSurfaceClaim.Type, SessionSurfaceClaimValues.Of(surface)));

        // Solo informa el canal: misma audiencia y sin "surface", así ningún servicio rechaza el token de la app.
        if (surface.IsApp())
            claims.Add(new Claim(SessionChannelClaim.Type, SessionChannelClaim.Mobile));

        // Solo para configurar el MFA exigido: audiencia propia, marca y vida corta (ver MfaEnrollmentToken).
        // Cambio obligatorio: gana sobre el solo-MFA (D-12); audiencia propia, marca y vida corta.
        if (passwordChangeOnly)
        {
            claims.Add(new Claim(PasswordChangeToken.ClaimType, PasswordChangeToken.Required));
            claims.Add(new Claim(PasswordChangeToken.MfaClaimType, user.MfaEnabled ? "true" : "false"));
        }
        else if (mfaEnrollmentOnly)
            claims.Add(new Claim(MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending));
        else if (operatorAttestationOnly)
            claims.Add(new Claim(OperatorAttestationToken.ClaimType, OperatorAttestationToken.Required));
        // CP-09 (D-91): el cliente del portal de una oficina cerrada solo descarga lo suyo; no exporta la oficina.
        else if (tenantExportOnly && user.ActorType == UserActorType.CustomerPortal)
            claims.Add(new Claim(ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly));
        // V2-F5-L12: audiencia normal (la aceptan los servicios del inventario); el Gateway y cada servicio la acotan.
        else if (tenantExportOnly)
        {
            claims.Add(new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly));
            // Sin la liberación de TaxOffix el token pide la exportación, pero no descarga.
            if (exportReleased)
                claims.Add(new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released));
        }
        // CP-03 (D-12): TenantAdmin de una oficina bloqueada con la exportación liberada.
        else if (blockedOfficeExport)
            claims.Add(
                new Claim(ClosedTenantExportAccess.BlockedOfficeClaimType, ClosedTenantExportAccess.BlockedOffice)
            );

        // El Gateway limita este token a pagar, pedir la exportación y salir.
        if (blockedOffice)
            claims.Add(new Claim(BlockedOfficeAccess.ClaimType, BlockedOfficeAccess.BillingBlocked));

        if (reauthenticatedAtUtc is { } reauthAt)
        {
            claims.Add(
                new Claim(
                    ClaimNames.ReauthenticatedAt,
                    new DateTimeOffset(DateTime.SpecifyKind(reauthAt, DateTimeKind.Utc))
                        .ToUnixTimeSeconds()
                        .ToString(CultureInfo.InvariantCulture),
                    ClaimValueTypes.Integer64
                )
            );
        }

        var minutes =
            passwordChangeOnly ? Math.Min(_options.AccessMinutes, _options.PasswordChangeAccessMinutes)
            : mfaEnrollmentOnly ? Math.Min(_options.AccessMinutes, _options.MfaEnrollmentAccessMinutes)
            : operatorAttestationOnly ? Math.Min(_options.AccessMinutes, _options.OperatorAttestationAccessMinutes)
            : _options.AccessMinutes;
        var audience =
            passwordChangeOnly ? PasswordChangeToken.Audience
            : mfaEnrollmentOnly ? MfaEnrollmentToken.Audience
            : operatorAttestationOnly ? OperatorAttestationToken.Audience
            : surface == SessionSurface.Account ? _options.AccountAudience
            : _options.Audience;
        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: audience,
            claims: claims,
            notBefore: now,
            expires: now.AddMinutes(minutes),
            signingCredentials: signingKeys.GetSigningCredentials()
        );

        return new AccessToken(new JwtSecurityTokenHandler().WriteToken(token), minutes * 60);
    }

    public AccessToken GenerateServiceToken(
        Guid tenantId,
        string clientId,
        IReadOnlyCollection<string> permissions,
        int lifetimeMinutes
    ) => GenerateScopedServiceToken(tenantId, clientId, permissions, [], _options.Audience, lifetimeMinutes);

    public AccessToken GenerateScopedServiceToken(
        Guid tenantId,
        string clientId,
        IReadOnlyCollection<string> permissions,
        IReadOnlyCollection<string> scopes,
        string audience,
        int lifetimeMinutes
    )
    {
        var now = DateTime.UtcNow;
        var subject = DeriveServicePrincipalId(clientId);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimNames.TenantId, tenantId.ToString()),
            new(ClaimNames.ActorType, "Service"),
            new("client_id", clientId),
        };
        claims.AddRange(permissions.Select(permission => new Claim(ClaimNames.Permission, permission)));
        claims.AddRange(scopes.Select(scope => new Claim("scope", scope)));

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: string.IsNullOrWhiteSpace(audience) ? _options.Audience : audience,
            claims: claims,
            notBefore: now,
            expires: now.AddMinutes(lifetimeMinutes),
            signingCredentials: signingKeys.GetSigningCredentials()
        );

        return new AccessToken(new JwtSecurityTokenHandler().WriteToken(token), lifetimeMinutes * 60);
    }

    public AccessToken GenerateTenantRegistrationTicket(string slug, string email, DateTime expiresAtUtc)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("purpose", "tenant-registration"),
            new("reg_slug", slug),
            new("reg_email", email),
        };

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now,
            expires: expiresAtUtc,
            signingCredentials: signingKeys.GetSigningCredentials()
        );

        var lifetimeSeconds = Math.Max(0, (int)(expiresAtUtc - now).TotalSeconds);
        return new AccessToken(new JwtSecurityTokenHandler().WriteToken(token), lifetimeSeconds);
    }

    /// <summary>Guid estable derivado del clientId para usarlo como 'sub' del principal de servicio.</summary>
    private static Guid DeriveServicePrincipalId(string clientId) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"service-principal:{clientId}")));
}
