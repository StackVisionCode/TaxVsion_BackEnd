using TaxVision.Notification.Domain.Emailing.Accounts;

namespace TaxVision.Notification.Application.Email.Accounts;

public interface IPlatformEmailAccountRepository
{
    Task<IReadOnlyList<PlatformEmailAccount>> ListAsync(CancellationToken ct);

    Task<PlatformEmailAccount?> GetAsync(string code, CancellationToken ct);

    Task AddAsync(PlatformEmailAccount account, CancellationToken ct);
}

/// <summary>Secretos que acepta hoy el webhook de SMTP2GO: el vigente y, 24 h, el anterior. Vacío = sin configurar.</summary>
public interface ISmtp2GoWebhookSecrets
{
    Task<IReadOnlyList<string>> AcceptedAsync(CancellationToken ct);
}

/// <summary>Olvida lo leído tras guardar: la siguiente lectura va a la BD. Las demás réplicas lo ven en 30 s.</summary>
public interface IPlatformEmailSettingsInvalidator
{
    void Invalidate();
}

public enum EmailAccountConnectionOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,

    /// <summary>No hay una consulta sin efectos (el secreto del webhook lo usa SMTP2GO, no nosotros).</summary>
    NotTestable = 4,
    NotConfigured = 5,
}

/// <summary>Resultado sin datos del proveedor: solo qué pasó y, si se rechazó, qué campo revisar.</summary>
public sealed record EmailAccountConnectionCheck(EmailAccountConnectionOutcome Outcome, string? RejectedField = null);

/// <summary>Prueba de conexión de solo lectura: nunca envía un correo.</summary>
public interface IPlatformEmailAccountTester
{
    /// <param name="candidate">Valores a probar antes de guardarlos; null prueba los que están en uso.</param>
    Task<EmailAccountConnectionCheck> TestAsync(
        string code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    );
}
