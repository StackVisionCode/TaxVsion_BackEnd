using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.Providers;

/// <summary>
/// Busca en los enviados del buzón un mensaje por su Message-ID (SCR-PC, reconciliación de resultados desconocidos).
/// La implementan Gmail y Graph; un SMTP manual no se puede buscar.
/// </summary>
public interface ISentMessageLookupClient
{
    ProviderCode ProviderCode { get; }

    /// <summary>Lanza <see cref="EmailProviderException"/> si no se puede preguntar ahora.</summary>
    Task<bool> SentMessageExistsAsync(
        Guid accountId,
        Guid tenantId,
        string internetMessageId,
        CancellationToken ct = default
    );
}
