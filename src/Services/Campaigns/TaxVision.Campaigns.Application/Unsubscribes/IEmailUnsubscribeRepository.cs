using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>Suscripciones al correo de campañas (MAIL-02).</summary>
public interface IEmailUnsubscribeRepository
{
    /// <summary>Por token, sin oficina (lo usa el endpoint público anónimo), con seguimiento.</summary>
    Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct);

    /// <summary>Las filas de esos correos (normalizados) en la oficina, con seguimiento.</summary>
    Task<IReadOnlyList<EmailUnsubscribe>> ListByEmailsAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emails,
        CancellationToken ct
    );

    Task AddAsync(EmailUnsubscribe row, CancellationToken ct);
}
