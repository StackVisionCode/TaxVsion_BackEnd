using System.Net.Mail;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

public sealed class PlatformEmergencyAccessOptions
{
    public const string SectionName = "PlatformEmergencyAccess";

    public bool Enabled { get; init; }
    public string? Email { get; init; }
    public string? Name { get; init; }
    public string? LastName { get; init; }
    public string? PasswordHash { get; init; }

    /// <summary>Horas hasta que la cuenta se cierra sola; se acota a 1–4.</summary>
    public int ExpiryHours { get; init; } = 4;
}

/// <summary>
/// Cuenta de emergencia (SEC-04): solo nace si no queda ningún Owner activo, con el rol Owner, marca y caducidad
/// (el job <see cref="BreakGlassExpiryService"/> la cierra). Si el correo ya es de una cuenta de emergencia anterior
/// inactiva, la reactiva con una ventana nueva; si es de un operador normal, no hace nada. El MFA lo exige la
/// política de operadores: entra con el token de enrolamiento, o con su desafío si ya tenía un factor. El hash viaja
/// solo por config (user-secrets/env) y el log nunca muestra el correo completo.
/// </summary>
public sealed class PlatformAdminEmergencyAccessService(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformEmergencyAccessOptions> options,
    IOptions<PlatformAuditOptions> auditOptions,
    IHostApplicationLifetime lifetime,
    ILogger<PlatformAdminEmergencyAccessService> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    private readonly PlatformEmergencyAccessOptions _options = options.Value;

    private enum Outcome
    {
        None,
        OwnerActive,
        OperatorExists,
        StillActive,
        Created,
        Reactivated,
        Rejected,
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return;

        var email = ValidatedEmail();
        var masked = OperatorInvitationHandlers.MaskEmail(email);
        var lifetime = TimeSpan.FromHours(Math.Clamp(_options.ExpiryHours, 1, 4));
        var outcome = Outcome.None;

        // Una unidad con outbox: la cuenta, su rol y los avisos se confirman juntos o no queda nada.
        await TransactionalJobUnit.RunAsync<AuthDbContext>(
            scopeFactory,
            async (unit, ct) =>
            {
                outcome = await ActivateAsync(unit, email, lifetime, ct);
                return outcome is Outcome.Created or Outcome.Reactivated;
            },
            logger,
            cancellationToken
        );

        Log(outcome, masked, lifetime);
    }

    private async Task<Outcome> ActivateAsync(
        JobUnitContext<AuthDbContext> unit,
        string email,
        TimeSpan lifetime,
        CancellationToken ct
    )
    {
        var services = unit.Services;
        // Todo ocurre en el tenant de plataforma; sin esto el filtro fail-closed del job no ve filas.
        services.GetRequiredService<TenantContext>().SetTenant(PlatformTenant.Id);
        await EnsurePlatformTenantAsync(unit.DbContext, ct);

        var roles = services.GetRequiredService<IRoleRepository>();
        var ownerRole =
            await roles.GetSystemRoleAsync(PlatformTenant.Id, Role.SystemPlatformOwner, ct)
            ?? throw new InvalidOperationException(
                "The Platform Owner role is missing. Apply Auth migrations before enabling emergency access."
            );

        // Se cuenta bajo el candado de la oficina: dos réplicas no crean dos cuentas.
        await services.GetRequiredService<ITenantAdminLock>().AcquireAsync(PlatformTenant.Id, ct);
        if (await services.GetRequiredService<IPlatformOwners>().CountActiveAsync(ct) > 0)
            return Outcome.OwnerActive;

        var users = services.GetRequiredService<IUserRepository>();
        var now = DateTime.UtcNow;
        var existing = await users.GetByEmailAsync(PlatformTenant.Id, email, UserAccountKind.Staff, ct);
        User account;
        Outcome result;
        if (existing is null || existing.Status == UserStatus.Offboarded)
        {
            var registered = User.RegisterBreakGlass(
                _options.Name!,
                _options.LastName!,
                email,
                _options.PasswordHash!,
                now,
                lifetime
            );
            if (registered.IsFailure)
                return Outcome.Rejected;
            account = registered.Value;
            await users.AddAsync(account, ct);
            result = Outcome.Created;
        }
        else if (existing.ActorType != UserActorType.PlatformAdmin || !existing.IsBreakGlass)
            return Outcome.OperatorExists;
        else if (existing.IsActive)
            return Outcome.StillActive;
        else
        {
            if (existing.ReactivateBreakGlass(now, lifetime).IsFailure)
                return Outcome.Rejected;
            account = existing;
            result = Outcome.Reactivated;
        }

        await BreakGlassActivation.GrantOwnerAndNotifyAsync(
            account,
            ownerRole,
            result == Outcome.Created,
            roles,
            services.GetRequiredService<IBreakGlassAccounts>(),
            auditOptions.Value,
            unit.Outbox,
            Guid.NewGuid().ToString("N"),
            ct
        );
        return result;
    }

    private void Log(Outcome outcome, string maskedEmail, TimeSpan lifetime)
    {
        switch (outcome)
        {
            case Outcome.OwnerActive:
                logger.LogInformation(
                    "Platform emergency access skipped for {Email}: an active platform owner exists.",
                    maskedEmail
                );
                break;
            case Outcome.OperatorExists:
                logger.LogWarning(
                    "Platform emergency access skipped: {Email} belongs to a regular operator.",
                    maskedEmail
                );
                break;
            case Outcome.StillActive:
                logger.LogInformation(
                    "Platform emergency access skipped: the emergency account {Email} is still active.",
                    maskedEmail
                );
                break;
            case Outcome.Created or Outcome.Reactivated:
                logger.LogWarning(
                    "Emergency platform owner {Email} {Outcome} for {Hours} hour(s). Set PlatformEmergencyAccess:Enabled=false "
                        + "now; another operator must review it within 24 hours.",
                    maskedEmail,
                    outcome == Outcome.Created ? "created" : "reactivated",
                    lifetime.TotalHours
                );
                break;
            default:
                logger.LogError(
                    "Platform emergency access for {Email} was not applied; nothing was saved.",
                    maskedEmail
                );
                break;
        }
    }

    private string ValidatedEmail()
    {
        var email = _options.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (
            !MailAddress.TryCreate(email, out var parsedEmail)
            || !string.Equals(parsedEmail.Address, email, StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new InvalidOperationException("PlatformEmergencyAccess:Email must contain a valid email.");
        }

        if (string.IsNullOrWhiteSpace(_options.Name) || string.IsNullOrWhiteSpace(_options.LastName))
        {
            throw new InvalidOperationException("PlatformEmergencyAccess:Name and LastName are required.");
        }

        if (!IsWellFormedPbkdf2Hash(_options.PasswordHash))
        {
            throw new InvalidOperationException(
                "PlatformEmergencyAccess:PasswordHash must be a PBKDF2 hash in \"base64(salt).base64(hash)\" format "
                    + "(16-byte salt, 32-byte key), matching Pbkdf2PasswordHasher's output."
            );
        }

        return email;
    }

    private static async Task EnsurePlatformTenantAsync(AuthDbContext db, CancellationToken ct)
    {
        var platformTenantExists = await db.Tenants.AnyAsync(
            tenant => tenant.Id == PlatformTenant.Id && tenant.Kind == TenantKind.Platform && tenant.IsActive,
            ct
        );
        if (!platformTenantExists)
        {
            throw new InvalidOperationException(
                "The reserved platform tenant is missing. Apply Auth migrations before enabling emergency access."
            );
        }
    }

    private static bool IsWellFormedPbkdf2Hash(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
            return false;

        var parts = hash.Split('.');
        if (parts.Length != 2)
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[0]);
            var key = Convert.FromBase64String(parts[1]);
            return salt.Length == 16 && key.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
